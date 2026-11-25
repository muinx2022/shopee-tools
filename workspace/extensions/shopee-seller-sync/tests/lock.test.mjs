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

test("cùng tab nhưng đang có khoá cũng bị từ chối (một khoá toàn cục); nhả đúng token thì lấy lại được", async () => {
  const { lock } = mk();
  const a = await lock.acquire({ owner: 1, kind: "sync" });
  assert.equal((await lock.acquire({ owner: 1, kind: "delete" })).ok, false);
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
