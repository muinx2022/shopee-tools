// Khoá chung giữa các tab (lock.js): chỉ một chủ tại một thời điểm, heartbeat gia hạn, quá TTL thì hết hạn (không kẹt khi tab chết), đóng tab thì nhả.
import test from "node:test";
import assert from "node:assert/strict";
import { createLockManager, memoryStore, LOCK_TTL_MS, HEARTBEAT_MS } from "../lock.js";

const mk = () => {
  const clock = { t: 1_000_000 };
  return { clock, lock: createLockManager(memoryStore(), () => clock.t) };
};

test("hai acquire đồng thời: chỉ một thắng (tuần tự hoá), người thua biết ai đang giữ và loại gì", async () => {
  const { lock } = mk();
  const [a, b] = await Promise.all([lock.acquire({ owner: 1, kind: "delete" }), lock.acquire({ owner: 2, kind: "sync" })]);
  assert.deepEqual([a.ok, b.ok], [true, false]);
  assert.deepEqual([b.holder.owner, b.holder.kind], [1, "delete"]);
});

test("tab KHÁC đang có khoá bị từ chối (một khoá toàn cục); nhả đúng token thì lấy lại được", async () => {
  const { lock } = mk();
  const a = await lock.acquire({ owner: 1, kind: "sync" });
  assert.equal((await lock.acquire({ owner: 2, kind: "delete" })).ok, false);
  assert.equal(await lock.release("sai-token"), false);
  assert.equal((await lock.status()).kind, "sync");
  assert.equal(await lock.release(a.token), true);
  assert.equal(await lock.status(), null);
  assert.equal((await lock.acquire({ owner: 1, kind: "delete" })).ok, true);
});

test("TTL: không heartbeat quá hạn thì tab khác lấy được; chủ cũ heartbeat sau đó bị báo MẤT khoá (false)", async () => {
  const { clock, lock } = mk();
  const a = await lock.acquire({ owner: 1, kind: "delete" });
  clock.t += LOCK_TTL_MS - 1;
  assert.equal((await lock.acquire({ owner: 2, kind: "sync" })).ok, false);
  clock.t += 2;
  assert.equal(await lock.status(), null);
  const b = await lock.acquire({ owner: 2, kind: "sync" });
  assert.equal(b.ok, true);
  assert.equal(await lock.heartbeat(a.token), false);
  assert.equal(await lock.release(a.token), false);                               // token cũ không nhả được khoá của chủ mới
  assert.equal((await lock.status()).owner, 2);
});

test("heartbeat gia hạn: đều tay thì không bao giờ hết hạn dù chạy lâu hơn TTL nhiều lần", async () => {
  const { clock, lock } = mk();
  const a = await lock.acquire({ owner: 1, kind: "delete" });
  for (let i = 0; i < 40; i++) {
    clock.t += HEARTBEAT_MS * 2;
    assert.equal(await lock.heartbeat(a.token), true);
  }
  assert.ok(clock.t - 1_000_000 > LOCK_TTL_MS * 3);
  assert.equal((await lock.acquire({ owner: 2, kind: "sync" })).ok, false);
});

test("releaseOwner: đóng tab thì nhả khoá của tab đó, không đụng khoá của tab khác", async () => {
  const { lock } = mk();
  await lock.acquire({ owner: 5, kind: "sync" });
  assert.equal(await lock.releaseOwner(6), false);
  assert.equal((await lock.status()).owner, 5);
  assert.equal(await lock.releaseOwner(5), true);
  assert.equal(await lock.status(), null);
});

test("nhịp heartbeat nhỏ hơn TTL nhiều lần (tab nền bị giãn timer vẫn kịp)", () => {
  assert.ok(LOCK_TTL_MS >= HEARTBEAT_MS * 6);
});

test("resume (còn được chấp nhận): tab vừa tải lại nhận lại khoá còn hạn của CHÍNH nó; tab khác vẫn bị từ chối; token cũ mất hiệu lực", async () => {
  const { lock } = mk();
  const a = await lock.acquire({ owner: 1, kind: "publish" });
  assert.equal((await lock.acquire({ owner: 2, kind: "publish", resume: true })).ok, false);          // tab khác
  const b = await lock.acquire({ owner: 1, kind: "publish", resume: true });
  assert.equal(b.ok, true);
  assert.notEqual(b.token, a.token);
  assert.equal(await lock.heartbeat(a.token), false);                                                  // trang cũ đã chết: token cũ không còn
  assert.equal(await lock.heartbeat(b.token), true);
});

test("cùng tab, khoá do content giữ (hiển thị) của trang cũ đã chết → acquire mới (hiển thị hoặc đồng bộ) lấy được; heartbeat / release của token cũ trả false", async () => {
  for (const kind of ["publish", "sync"]) {
    const { clock, lock } = mk();
    const dead = await lock.acquire({ owner: 1, kind: "publish" });
    clock.t += 90_000;                                                             // trang cũ đã chết ~90 giây, khoá chưa hết hạn
    const fresh = await lock.acquire({ owner: 1, kind });
    assert.equal(fresh.ok, true, kind);
    assert.notEqual(fresh.token, dead.token);
    assert.equal(await lock.heartbeat(dead.token), false);                         // trang cũ (nếu còn sống) mất khoá → tự dừng
    assert.equal(await lock.release(dead.token), false);
    assert.equal(await lock.heartbeat(fresh.token), true);
    assert.equal((await lock.status()).kind, kind);
  }
});

test("cùng tab nhưng khoá là attachVideo (background giữ xuyên các lần chuyển trang) → KHÔNG lấy được; tab khác đang giữ hiển thị → từ chối", async () => {
  const { lock } = mk();
  const v = await lock.acquire({ owner: 1, kind: "attachVideo" });
  for (const kind of ["sync", "publish", "delete"]) {
    const r = await lock.acquire({ owner: 1, kind });
    assert.equal(r.ok, false, kind);
    assert.deepEqual([r.holder.owner, r.holder.kind], [1, "attachVideo"]);
  }
  assert.equal(await lock.heartbeat(v.token), true);
  const { lock: l2 } = mk();
  await l2.acquire({ owner: 1, kind: "publish" });
  const o = await l2.acquire({ owner: 2, kind: "publish" });
  assert.equal(o.ok, false);
  assert.equal(o.holder.owner, 1);
});

test("attachVideo chia sẻ (shared: true): nhiều tab khác nhau cùng giữ khoá thành công; cùng một tab không lấy trùng; chặn sync/delete/publish/attachVideo độc quyền tới khi TẤT CẢ tab nhả", async () => {
  const store = memoryStore();
  const clock = { t: 2_000_000 };
  const lock = createLockManager(store, () => clock.t);

  const [t1, t2, t3] = await Promise.all([
    lock.acquire({ owner: 10, kind: "attachVideo", shared: true }),
    lock.acquire({ owner: 20, kind: "attachVideo", shared: true }),
    lock.acquire({ owner: 30, kind: "attachVideo", shared: true }),
  ]);
  assert.deepEqual([t1.ok, t2.ok, t3.ok], [true, true, true]);
  assert.equal(new Set([t1.token, t2.token, t3.token]).size, 3);

  // Chính owner đang giữ attachVideo không được lấy thêm (không reclaim attachVideo)
  const dup = await lock.acquire({ owner: 20, kind: "attachVideo", shared: true });
  assert.equal(dup.ok, false);
  assert.deepEqual([dup.holder.owner, dup.holder.kind], [20, "attachVideo"]);

  // Mọi thao tác khác (sync, delete, publish, deleteLive, reconfirm) và attachVideo độc quyền (shared: false) đều bị chặn
  for (const [owner, kind, shared] of [
    [40, "sync", false],
    [40, "delete", false],
    [10, "publish", false],
    [40, "deleteLive", false],
    [40, "reconfirm", false],
    [40, "attachVideo", false],
  ]) {
    const blocked = await lock.acquire({ owner, kind, shared });
    assert.equal(blocked.ok, false, `${owner}:${kind}:${shared}`);
    assert.equal(blocked.holder.kind, "attachVideo");
  }

  // status() trả đúng khuôn 3 trường của holder đầu tiên (không thêm trường lạ)
  assert.deepEqual(await lock.status(), { kind: "attachVideo", owner: 10, ageMs: 0 });

  // Nhả từng tab độc lập: còn ít nhất 1 tab giữ thì vẫn chặn sync
  assert.equal(await lock.release(t1.token), true);
  assert.equal(await lock.release(t1.token), false);
  assert.deepEqual(await lock.status(), { kind: "attachVideo", owner: 20, ageMs: 0 });
  assert.equal((await lock.acquire({ owner: 40, kind: "sync" })).ok, false);

  // Đóng tab 20 qua releaseOwner chỉ gỡ tab 20, tab 30 vẫn còn sống
  assert.equal(await lock.releaseOwner(20), true);
  assert.equal(await lock.heartbeat(t2.token), false);
  assert.equal(await lock.heartbeat(t3.token), true);
  assert.equal((await lock.acquire({ owner: 40, kind: "delete" })).ok, false);

  // Tab cuối cùng nhả → store về null, status() trả null, thao tác khác vào được
  assert.equal(await lock.release(t3.token), true);
  assert.equal(await store.get(), null);
  assert.equal(await lock.status(), null);
  assert.equal((await lock.acquire({ owner: 40, kind: "sync" })).ok, true);
});

test("tương thích ngược dữ liệu khoá đơn cũ trong store + TTL riêng từng tab trong chế độ shared", async () => {
  const clock = { t: 5_000_000 };
  const store = memoryStore({ token: "legacy-tok", owner: 7, kind: "sync", startedAt: clock.t - 1000, heartbeatAt: clock.t - 1000 });
  const lock = createLockManager(store, () => clock.t);

  assert.deepEqual(await lock.status(), { kind: "sync", owner: 7, ageMs: 1000 });
  assert.equal((await lock.acquire({ owner: 8, kind: "attachVideo", shared: true })).ok, false);
  assert.equal(await lock.heartbeat("legacy-tok"), true);
  assert.equal(await lock.release("legacy-tok"), true);
  assert.equal(await store.get(), null);

  // Hai tab shared: chỉ tab 1 gia hạn, tab 2 chết quá TTL → tab 2 tự rụng, tab 1 vẫn giữ khoá
  const a = await lock.acquire({ owner: 1, kind: "attachVideo", shared: true });
  const b = await lock.acquire({ owner: 2, kind: "attachVideo", shared: true });
  for (let i = 0; i < 15; i++) {
    clock.t += HEARTBEAT_MS;
    assert.equal(await lock.heartbeat(a.token), true);
  }
  assert.equal(await lock.heartbeat(b.token), false);
  // Tab 2 đã hết hạn nên có thể bắt đầu lượt shared mới trên tab 2
  const b2 = await lock.acquire({ owner: 2, kind: "attachVideo", shared: true });
  assert.equal(b2.ok, true);
  assert.equal(await lock.release(a.token), true);
  assert.equal(await lock.release(b2.token), true);
  assert.equal(await store.get(), null);
});
