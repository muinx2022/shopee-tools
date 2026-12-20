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
  const live = (lock) => lock && now() - lock.heartbeatAt <= LOCK_TTL_MS;

  return {
    /** Lấy khoá. Đang có khoá còn hạn của TAB KHÁC → { ok:false, holder }. Khoá còn hạn của CHÍNH tab này: một tab chỉ có MỘT content script nên nếu trang hiện tại đang xin khoá thì khoá
     * do content giữ (mọi loại trừ "attachVideo") là của trang cũ đã chết (tải lại trang không nhả được khoá) → nhận lại cho mọi loại; "attachVideo" do background giữ xuyên các lần chuyển trang
     * của tab nên KHÔNG BAO GIỜ bị lấy. Token cũ khi đó mất hiệu lực: heartbeat / release của trang cũ (nếu còn sống) trả false → nó tự dừng.
     * resume:true (lượt hiển thị chạy tiếp sau tải lại) giữ lại cho tương thích — nay đã nằm trong quy tắc trên. */
    acquire: ({ owner, kind }) => serial(async () => {
      const cur = await store.get();
      const mine = live(cur) && cur.owner === owner && cur.kind !== VIDEO_KIND;
      if (live(cur) && !mine) return { ok: false, holder: { owner: cur.owner, kind: cur.kind, ageMs: now() - cur.startedAt } };
      const lock = { token: `${now().toString(36)}-${++seq}`, owner, kind, startedAt: now(), heartbeatAt: now() };
      await store.set(lock);
      return { ok: true, token: lock.token };
    }),
    /** Gia hạn. Sai token (khoá đã hết hạn / bị thay) → false: chủ cũ phải coi như MẤT khoá. */
    heartbeat: (token) => serial(async () => {
      const cur = await store.get();
      if (!cur || cur.token !== token) return false;
      await store.set({ ...cur, heartbeatAt: now() });
      return true;
    }),
    release: (token) => serial(async () => {
      const cur = await store.get();
      if (!cur || cur.token !== token) return false;
      await store.set(null);
      return true;
    }),
    /** Tab đóng: nhả mọi khoá của tab đó. */
    releaseOwner: (owner) => serial(async () => {
      const cur = await store.get();
      if (!cur || cur.owner !== owner) return false;
      await store.set(null);
      return true;
    }),
    status: () => serial(async () => {
      const cur = await store.get();
      return live(cur) ? { kind: cur.kind, owner: cur.owner, ageMs: now() - cur.startedAt } : null;
    }),
  };
}

/** Kho lưu trong bộ nhớ (test, hoặc khi chrome.storage.session không có). */
export function memoryStore(initial = null) {
  let value = initial;
  return { get: async () => value, set: async (v) => { value = v; } };
}
