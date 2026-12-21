// Khoá DÙNG CHUNG giữa các tab Seller Centre cho thao tác xoá / hiển thị bản nháp / đồng bộ (GĐ14): hai tab cùng chạy (đồng bộ đè lên xoá, hai lượt xoá cùng lúc) là nguy hiểm,
// mà cờ `busy` trong content script chỉ khoá trong MỘT tab. Background giữ một khoá toàn cục có heartbeat: tab đang chạy gửi heartbeat đều; quá TTL không
// có heartbeat (tab treo / đóng / extension nạp lại) thì khoá hết hạn, tab khác lấy được — không kẹt vĩnh viễn. Đóng tab thì nhả ngay (releaseOwner).
// Không đụng chrome.* — kho lưu (store) và đồng hồ truyền vào được (test Node); background dùng chrome.storage.session để sống sót qua việc service worker
// bị tạm dừng. Mọi thao tác nối đuôi nhau (mutex) nên hai lần acquire đồng thời không cùng thắng.

/** Quá chừng này không có heartbeat thì khoá hết hạn. Lớn hơn nhiều so với nhịp heartbeat (10 giây) vì tab nền bị trình duyệt giãn timer tới ~1 phút. */
export const LOCK_TTL_MS = 120_000;
export const HEARTBEAT_MS = 10_000;

/** Loại khoá do background (video-run.js) giữ xuyên các lần chuyển trang của tab — không bao giờ bị content của chính tab đó lấy đi. */
const VIDEO_KIND = "attachVideo";

let seq = 0;

/** @param {{ get: () => Promise<object|null>, set: (v: object|null) => Promise<void> }} store @param {() => number} [now] */
export function createLockManager(store, now = Date.now) {
  let chain = Promise.resolve();
  const serial = (fn) => {
    const run = chain.then(fn, fn);
    chain = run.then(() => {}, () => {});
    return run;
  };
  const live = (lock) => Boolean(lock) && typeof lock.heartbeatAt === "number" && now() - lock.heartbeatAt <= LOCK_TTL_MS;
  const normalize = (raw) => {
    if (!raw || typeof raw !== "object") return [];
    if (Array.isArray(raw.holders)) return raw.holders.filter((h) => h && typeof h === "object");
    if (typeof raw.token === "string") return [raw];
    return [];
  };
  const writeHolders = async (holders) => {
    await store.set(holders.length > 0 ? { holders } : null);
  };
  const holderInfo = (h) => ({ owner: h.owner, kind: h.kind, ageMs: now() - h.startedAt });

  return {
    /** Lấy khoá. Đang có khoá còn hạn của TAB KHÁC → { ok:false, holder }. Khoá còn hạn của CHÍNH tab này: một tab chỉ có MỘT content script nên nếu trang hiện tại đang xin khoá thì khoá
     * do content giữ (mọi loại trừ "attachVideo") là của trang cũ đã chết (tải lại trang không nhả được khoá) → nhận lại cho mọi loại; "attachVideo" do background giữ xuyên các lần chuyển trang
     * của tab nên KHÔNG BAO GIỜ bị lấy. Token cũ khi đó mất hiệu lực: heartbeat / release của trang cũ (nếu còn sống) trả false → nó tự dừng.
     * Khi kind === "attachVideo" && shared === true: cho phép nhiều tab khác nhau cùng giữ khoá attachVideo chia sẻ, miễn không có holder khác loại hoặc attachVideo độc quyền. */
    acquire: ({ owner, kind, shared = false }) => serial(async () => {
      const alive = normalize(await store.get())
        .filter(live)
        .filter((h) => !(h.owner === owner && h.kind !== VIDEO_KIND));
      const wantSharedVideo = kind === VIDEO_KIND && shared === true;
      if (wantSharedVideo) {
        const canShare = alive.every((h) => h.kind === VIDEO_KIND && h.shared === true && h.owner !== owner);
        if (!canShare) {
          const blocker = alive.find((h) => h.owner === owner) ?? alive.find((h) => !(h.kind === VIDEO_KIND && h.shared === true)) ?? alive[0];
          return { ok: false, holder: holderInfo(blocker) };
        }
        const t = now();
        const lock = { token: `${t.toString(36)}-${++seq}`, owner, kind, shared: true, startedAt: t, heartbeatAt: t };
        await writeHolders([...alive, lock]);
        return { ok: true, token: lock.token };
      }
      if (alive.length > 0) return { ok: false, holder: holderInfo(alive[0]) };
      const t = now();
      const lock = { token: `${t.toString(36)}-${++seq}`, owner, kind, shared: false, startedAt: t, heartbeatAt: t };
      await writeHolders([lock]);
      return { ok: true, token: lock.token };
    }),
    /** Gia hạn. Sai token (khoá đã bị chủ khác thay / đã nhả) → false: chủ cũ phải coi như MẤT khoá. Đồng thời dọn các holder khác đã quá hạn. */
    heartbeat: (token) => serial(async () => {
      const list = normalize(await store.get());
      const idx = list.findIndex((h) => h.token === token);
      if (idx < 0) return false;
      const updated = { ...list[idx], heartbeatAt: now() };
      const next = list.map((h, i) => (i === idx ? updated : h)).filter((h, i) => i === idx || live(h));
      await writeHolders(next);
      return true;
    }),
    release: (token) => serial(async () => {
      const list = normalize(await store.get());
      const idx = list.findIndex((h) => h.token === token);
      if (idx < 0) return false;
      const next = list.filter((h, i) => i !== idx && live(h));
      await writeHolders(next);
      return true;
    }),
    /** Tab đóng: nhả mọi khoá của tab đó. */
    releaseOwner: (owner) => serial(async () => {
      const list = normalize(await store.get());
      if (!list.some((h) => h.owner === owner)) return false;
      const next = list.filter((h) => h.owner !== owner && live(h));
      await writeHolders(next);
      return true;
    }),
    status: () => serial(async () => {
      const first = normalize(await store.get()).find(live);
      return first ? holderInfo(first) : null;
    }),
    holders: () => serial(async () => normalize(await store.get()).filter(live).map(holderInfo)),
  };
}

/** Kho lưu trong bộ nhớ (test, hoặc khi chrome.storage.session không có). */
export function memoryStore(initial = null) {
  let value = initial;
  return { get: async () => value, set: async (v) => { value = v; } };
}
