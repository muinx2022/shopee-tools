// Lệnh cấp SHOP: SSO sang Seller Centre → trang chọn shop → mở "Chi tiết" một shop → đọc "Chờ Lấy Hàng"
// → đóng tab shop về picker. Chạy TRƯỚC mọi việc cấp đơn (flow-orders/flow-address/flow-returns).
//
// Kiểu tài khoản "VÀO THẲNG banhang" (cuối file): KHÔNG có subaccount/picker. Ba lệnh cấp shop nhận cờ `direct`
// (đi KÈM TỪNG LỆNH do C# gửi — KHÔNG giữ trong ctx vì service worker MV3 chết/dựng lại giữa chừng là mất) và rẽ
// sang nhánh `*Direct` ở cuối file; nhánh KHÔNG direct không đổi một dòng hành vi.
import { ctx, send, ensureListTab, LOI_MAT_TAB_SHOP, isManagedShopTab } from "./core.js";
import { execInTab } from "./exec.js";
import { BANHANG_HOSTS, SUBACCOUNT_HOSTS, SHOP_LIST_URL, SELLER_HOME_URL, SELLER_LOGIN_HOSTS, MAX_SHOP_PAGES } from "./constants.js";
import {
  pageIsLoginForm, pageLocateByText, pageDumpClickables, pageShopRowCount,
  pageScanShopList, pageReadToShip, pageScrollDetailIntoView, pageLocateDetailRect, pageReadShopInfo,
  pageHighlightShopRow, pageShopPickerState, pageLocateShopPagerNext, pageLocateShopPagerPrev,
  pageLocateShopPagerPage, pageDumpShopPager,
} from "./page-funcs.js";
import { sleep } from "./shared/util.js";
import { waitForTabComplete } from "./shared/tab-wait.js";
import { dbgDetach, ensureDbg, trustedClick } from "./shared/dbg-input.js";

// Ghi ctx.shopTabId + LƯU BỀN vào chrome.storage.session. Vì sao phải bền: `ctx` nằm trong bộ nhớ service
// worker, mà SW MV3 bị giết/dựng lại liên tục giữa hai shop; SW mới có shopTabId = null nên MỌI lệnh cấp đơn
// sau đó không còn tab shop (trước 11/08/2026 chúng lùi im lặng về tab picker và thao tác THẬT lên shop sai).
// Đi qua ĐÚNG một hàm này để không có đường nào gán ctx.shopTabId mà quên lưu.
function nhoTabShop(tabId) {
  // Tăng THẾ HỆ trước khi ghi: `khoiPhucTabShop` (background.js) đang validate dở giữa chừng sẽ thấy thế hệ
  // đổi và BỎ kết quả — ghi chủ động ở đây luôn thắng bản khôi phục từ storage (vốn có thể đã cũ vài ms).
  ctx.theHeTabShop++;
  ctx.shopTabId = tabId;
  try { chrome.storage.session.set({ shopTabId: tabId }); } catch (e) {}
}

// Dọn tab banhang MỒ CÔI ngay trước khi bấm "Chi tiết".
//
// Vì sao cần: đường hết giờ 30s bên dưới `return` mà KHÔNG gọi `nhoTabShop`, nên một tab shop mở ở giây thứ 31
// không ai còn cầm id — `doCloseShopTab` thấy `ctx.shopTabId == null` nên chỉ điều hướng picker chứ không đóng
// nó. Tab thừa đó ở lại mãi, và vì `ensureListTab` lấy tab khớp CUỐI CÙNG (SW MV3 chết theo chu kỳ nên gần như
// lần nào cũng phải dò lại), `listTabId` có thể bám thẳng vào nó ⇒ cú click "Chi tiết" kế tiếp bắn vào tab sai
// và lượt chờ 30s lại hết giờ. Đúng cái vòng xoáy làm 18 lỗi trong 8 ngày gom thành 6 chuỗi 3 shop liên tiếp.
//
// CHỈ đóng tab khác CẢ `listTabId` LẪN `shopTabId`: `shopTabId` đáng lẽ đã null ở đây (shop trước đã đóng tab),
// nhưng SW vừa dựng lại có thể vừa khôi phục id từ storage — đóng nhầm nó là tự cắt tay mình.
// Đóng được cái nào thì NÓI RA (`progress` chỉ để log): dọn im lặng thì lần sau không ai biết đã dọn gì.
export async function donTabShopMoCoi() {
  let tabs;
  try { tabs = await chrome.tabs.query({ url: "https://banhang.shopee.vn/*" }); } catch (e) { return; }
  const daDong = [];
  for (const t of tabs) {
    if (t.id === ctx.listTabId || isManagedShopTab(t.id)) continue;
    try { await chrome.tabs.remove(t.id); daDong.push(t.url || t.pendingUrl || String(t.id)); } catch (e) {}
  }
  if (daDong.length) {
    send({
      action: "progress",
      message: "dọn " + daDong.length + " tab banhang MỒ CÔI trước khi bấm Chi tiết: [" + daDong.join(" | ") + "]",
    });
  }
}

export async function closeWorkerShopTabs(keepTabSlot = null) {
  const map = ctx.workerShopTabs;
  const keepKey = Number.isInteger(keepTabSlot) && keepTabSlot >= 2 ? String(keepTabSlot) : null;
  const hasKeep = keepKey !== null && map && typeof map === "object" && map[keepKey] != null;
  const keepId = hasKeep ? map[keepKey] : null;
  const ids = map && typeof map === "object" ? [...new Set(Object.values(map).filter((id) => id != null))] : [];
  const nextMap = hasKeep ? { [keepKey]: keepId } : {};
  ctx.theHeWorkerTabs = (ctx.theHeWorkerTabs || 0) + 1;
  ctx.workerShopTabs = nextMap;
  try { chrome.storage.session.set({ workerShopTabs: nextMap }); } catch (e) {}
  let closed = 0;
  for (const id of ids) {
    if (id === keepId || id === ctx.listTabId || id === ctx.shopTabId) continue;
    try { await chrome.tabs.remove(id); closed++; } catch (e) {}
  }
  return closed;
}

export async function doCloseWorkerShopTabs(cmd) {
  let closed = 0;
  try { closed = await closeWorkerShopTabs(cmd && cmd.keepTabSlot); } catch (e) { closed = 0; }
  send({
    action: "pageData",
    kind: "workerTabsClosed",
    token: String((cmd && cmd.token) || ""),
    data: { ok: true, closed },
  });
}

// GĐ4: đóng tab shop hiện tại rồi VỀ picker /portal/shop (giữa các shop). Shop thường mở ở TAB RIÊNG (shopTabId
// khác listTabId) → chỉ đóng tab đó, picker (listTabId) còn nguyên. Nếu shop mở CÙNG tab picker → điều hướng
// listTabId về /portal/shop. Cuối cùng poll tr[data-row-key] để chắc chắn picker sẵn sàng cho shop kế.
export async function doCloseShopTab(direct, shopId) {
  await closeWorkerShopTabs();
  if (direct === true) { await doCloseShopTabDirect(shopId); return; }
  if (ctx.shopTabId != null && ctx.shopTabId !== ctx.listTabId) {
    try { await chrome.tabs.remove(ctx.shopTabId); } catch (e) {}
    nhoTabShop(null);
  } else if (ctx.listTabId != null) {
    // Shop mở cùng tab picker (hoặc không rõ) → đưa picker về /portal/shop.
    try { await chrome.tabs.update(ctx.listTabId, { url: SHOP_LIST_URL }); } catch (e) {}
    await waitForTabComplete(ctx.listTabId, 20000);
    nhoTabShop(null);
  }
  if (ctx.listTabId == null) { send({ action: "shopTabClosed", ok: false }); return; }
  const st = await ensureShopPicker(ctx.listTabId); // "ok" | "verify" | "stuck"
  if (st === "verify") {
    let u = "";
    try { u = (await chrome.tabs.get(ctx.listTabId)).url || ""; } catch (e) {}
    send({ action: "captcha", message: u });
    return;
  }
  send({ action: "shopTabClosed", ok: st === "ok" });
}

// SSO từ trang tài khoản subaccount (/account, đã đăng nhập nhờ cookie) → "Kênh Người bán" → tab banhang →
// trang CHỌN SHOP (/portal/shop, picker tất-cả-shop — né sticky-shop server-side khi mở thẳng /portal/shop).
export async function gotoSellerCentre() {
  if (!(await ensureListTab(SUBACCOUNT_HOSTS))) {
    send({ action: "error", message: "chưa thấy tab subaccount/account để mở Kênh Người bán — SW thấy: [" + ctx.lastTabUrls.join(" | ") + "]" });
    return;
  }

  // Trang /account có thể ra FORM LOGIN nếu cookie hết hạn — bản sạch KHÔNG tự điền (đã bỏ khi pivot GĐ2).
  let isLogin = false;
  try { isLogin = await execInTab(ctx.listTabId, pageIsLoginForm, []); } catch (e) {}
  if (isLogin) {
    send({ action: "error", message: "bản sạch gặp trang đăng nhập subaccount (cookie hết hạn) — cần đăng nhập lại" });
    return;
  }

  // Trên /account (đã đăng nhập) → tìm "Kênh Người bán". POLL ~10s (SPA render trễ); mỗi vòng thử thêm click
  // "Tài khoản của tôi" (có thể là menu xổ ra chứa entry). Không thấy → DUMP các mục bấm được để biết nhãn thật.
  const sellerSel = ["span.entry-text", ".entry", "a", "span", "div", "[role='button']", "[role='menuitem']", "li"];
  const sellerRe = "kenh nguoi ban|seller\\s*cent(re|er)|seller\\s*channel|nguoi ban";
  let seller = null;
  let triedAcc = false;
  const sdl = Date.now() + 10000;
  while (Date.now() < sdl) {
    try { seller = await execInTab(ctx.listTabId, pageLocateByText, [sellerSel, sellerRe]); } catch (e) { seller = null; }
    if (seller) break;
    if (!triedAcc) {
      const acc = await execInTab(ctx.listTabId, pageLocateByText, [["li", "a", "div", "span", "[role='menuitem']"], "tai khoan cua toi|my account"]);
      if (acc) { await trustedClick(ctx.listTabId, acc.x, acc.y); await sleep(1500); }
      triedAcc = true;
    }
    await sleep(600);
  }
  if (!seller) {
    let dump = "[]"; try { dump = await execInTab(ctx.listTabId, pageDumpClickables, []); } catch (e) {}
    let u = ""; try { u = (await chrome.tabs.get(ctx.listTabId)).url || ""; } catch (e) {}
    send({ action: "error", message: "không thấy 'Kênh Người bán' trên " + u + " — các mục bấm được: " + dump });
    return;
  }

  const before = (await chrome.tabs.query({ url: "https://banhang.shopee.vn/*" })).map((t) => t.id);
  const subTabId = ctx.listTabId;
  await trustedClick(ctx.listTabId, seller.x, seller.y);

  // Theo tab banhang MỚI hoặc tab subaccount tự điều hướng sang banhang.
  const deadline = Date.now() + 90000;
  let found = null;
  while (Date.now() < deadline) {
    const tabs = await chrome.tabs.query({ url: "https://banhang.shopee.vn/*" });
    const cand = tabs.find((t) => before.indexOf(t.id) === -1);
    if (cand) { found = cand; break; }
    try {
      const lt = await chrome.tabs.get(subTabId);
      if (lt && lt.url && lt.url.indexOf("banhang.shopee.vn") >= 0) { found = lt; break; }
    } catch (e) {}
    await sleep(600);
  }
  if (!found) { send({ action: "error", message: "bấm 'Kênh Người bán' xong chờ 90s chưa thấy Seller Centre" }); return; }

  ctx.listTabId = found.id;
  nhoTabShop(null);
  // Áp lệnh chặn SDK chat NGAY khi biết tab Seller Centre, TRƯỚC lúc chờ nó load xong: chặn kịp thì
  // chateasy/minichat không bao giờ được nạp trên tab này. Nuốt lỗi sẵn bên trong, không phá luồng.
  await ensureDbg(ctx.listTabId);
  await waitForTabComplete(ctx.listTabId, 15000);
  let url = "";
  try { url = (await chrome.tabs.get(ctx.listTabId)).url || ""; } catch (e) {}
  if (/\/verify/i.test(url)) { send({ action: "captcha", message: url }); return; }

  // Đảm bảo VỀ ĐƯỢC picker /portal/shop (poll tr[data-row-key]); có thể vẫn bị sticky-redirect → điều hướng lại 1 lần.
  const st = await ensureShopPicker(ctx.listTabId);
  if (st === "verify") {
    let u = "";
    try { u = (await chrome.tabs.get(ctx.listTabId)).url || ""; } catch (e) {}
    send({ action: "captcha", message: u });
    return;
  }
  if (st !== "ok") {
    send({ action: "error", message: "không về được trang chọn shop (/portal/shop) — có thể vẫn dính shop cũ (sticky) hoặc bảng chưa render" });
    return;
  }

  // Picker OK → đóng tab subaccount (nếu là tab riêng) rồi báo sẵn sàng.
  if (subTabId !== ctx.listTabId) { try { await chrome.tabs.remove(subTabId); } catch (e) {} }
  send({ action: "atSellerCentre" });
}

/// Hạn tổng của `ensureShopPicker` (ms) — gom thành object để test rút ngắn (ca "picker kẹt"); production 30 giây, KHÔNG đổi.
export const NHIP_PICKER = { tongMs: 30000 };

// Về/chờ trang chọn shop: poll tr[data-row-key] tới ~30s; nếu chưa ở /portal/shop thì điều hướng lại MỘT lần.
// Trả "ok" (thấy bảng shop) | "verify" (rơi trang xác minh) | "stuck" (hết giờ, có thể vẫn dính shop cũ).
async function ensureShopPicker(tabId) {
  const overall = Date.now() + NHIP_PICKER.tongMs;
  let navigated = false;
  while (Date.now() < overall) {
    let u = "";
    try { u = (await chrome.tabs.get(tabId)).url || ""; } catch (e) {}
    if (/\/verify/i.test(u)) return "verify";
    let n = 0;
    try { n = (await execInTab(tabId, pageShopRowCount, [])) || 0; } catch (e) { n = 0; }
    if (n > 0) return "ok";
    if (u.indexOf("/portal/shop") < 0 && !navigated) {
      navigated = true;
      try { await chrome.tabs.update(tabId, { url: SHOP_LIST_URL }); } catch (e) {}
      await waitForTabComplete(tabId, 20000);
      continue;
    }
    await sleep(700);
  }
  return "stuck";
}

/// Các nhịp/hạn của phân trang bảng chọn shop (/portal/shop) — gom object để test rút ngắn; production giữ nguyên.
export const NHIP_PHAN_TRANG_SHOP = {
  nghiDoLaiMs: 400,             // nhịp nghỉ giữa lần đo 1 (cuộn) và lần đo 2 (toạ độ thật) nút pager — cùng nhịp pager.js
  choDoiTrangMs: 10000,         // chờ bảng shop đổi hàng sau cú bấm pager
  nhipPollMs: 300,              // nhịp poll kiểm bảng đổi
  nghiSauLatMs: 400,            // nghỉ lắng ngắn sau khi trang mới đã hiện dòng
  soLanBamLai: 1,               // số lần bấm lại khi click trượt thật (cả dòng lẫn activePage đều chưa đổi)
  choDongTrangHienTaiMs: 15000, // poll chờ dòng khi KHÔNG có pager (giữ nguyên hành vi 1 trang cũ)
  choDongKhiCoPagerMs: 1000,    // khi CÓ pager & bảng đã có dòng, chờ ngắn trước khi lật sang trang khác
};

async function docTrangThaiPicker(tabId) {
  try {
    const r = await execInTab(tabId, pageShopPickerState, []);
    return r && typeof r === "object" ? r : null;
  } catch (e) { return null; }
}

// Tìm nút pager theo HAI NHỊP: nhịp 1 kiểm xem có nút + cuộn instant; nếu có nút thì gắn debugger TRƯỚC
// (banner "đang gỡ lỗi" đẩy viewport xuống ~40px) rồi nghỉ ngắn và đo nhịp 2 để cú bấm đầu tiên trúng tâm.
// Nếu không có nút / đã là trang active → trả NGAY (không gắn debugger, không ngủ).
async function timNutPagerHaiNhip(tabId, pageFunc, args, daHuy) {
  let nhip1 = null;
  try { nhip1 = await execInTab(tabId, pageFunc, args || []); } catch (e) { nhip1 = null; }
  if (!nhip1 || nhip1.alreadyActive) return nhip1;
  if (daHuy && daHuy()) return null;
  await ensureDbg(tabId);
  if (daHuy && daHuy()) return null;
  if (NHIP_PHAN_TRANG_SHOP.nghiDoLaiMs > 0) await sleep(NHIP_PHAN_TRANG_SHOP.nghiDoLaiMs);
  if (daHuy && daHuy()) return null;
  let nhip2 = null;
  try { nhip2 = await execInTab(tabId, pageFunc, args || []); } catch (e) { nhip2 = null; }
  return nhip2 || nhip1;
}

// Chờ các dòng shop (rowSig) THẬT SỰ đổi so với `before`, bỏ qua trạng thái đang tải (0 dòng / spinner).
// Phân biệt rõ "pager đã nhảy số trang nhưng API chậm" (pagerJumped) với "click trượt thật" (unchanged) để
// caller KHÔNG bấm chồng lần 2 gây nhảy cóc mất trang.
async function choBangShopDoi(tabId, before, timeoutMs, daHuy) {
  const beforeSig = before && before.rowSig ? before.rowSig : "";
  const beforePage = before && before.activePage ? before.activePage : "";
  const dl = Date.now() + timeoutMs;
  let last = null;
  while (Date.now() < dl) {
    if (daHuy && daHuy()) return { status: "cancelled" };
    await sleep(NHIP_PHAN_TRANG_SHOP.nhipPollMs);
    if (daHuy && daHuy()) return { status: "cancelled" };
    const u = await urlCuaTab(tabId);
    if (/\/verify/i.test(u)) return { status: "verify", url: u };
    last = await docTrangThaiPicker(tabId);
    if (!last || last.count === 0 || last.loading) continue;
    if (last.rowSig && last.rowSig !== beforeSig) return { status: "changed", state: last };
  }
  if (daHuy && daHuy()) return { status: "cancelled" };
  const u = await urlCuaTab(tabId);
  if (/\/verify/i.test(u)) return { status: "verify", url: u };
  last = await docTrangThaiPicker(tabId);
  if (!last || last.count === 0 || last.loading) return { status: "loading", state: last };
  if (last.rowSig && last.rowSig !== beforeSig) return { status: "changed", state: last };
  if (beforePage && last.activePage && last.activePage !== beforePage) return { status: "pagerJumped", state: last };
  return { status: "unchanged", state: last };
}

// Bấm một nút pager (Next / Prev / số trang) bằng trustedClick và chờ bảng đổi dòng.
// Nếu trượt thật → bấm lại tối đa `soLanBamLai` lần; nếu pager đã nhảy / đang tải → CHỈ chờ thêm, không bấm lại.
async function bamNutPagerVaChoDoi(tabId, pageFunc, args, daHuy) {
  const before = await docTrangThaiPicker(tabId);
  const nut = await timNutPagerHaiNhip(tabId, pageFunc, args, daHuy);
  if (daHuy && daHuy()) return { ok: false, cancelled: true };
  if (!nut) return { ok: false, noButton: true, state: before };
  if (nut.alreadyActive) return { ok: true, alreadyActive: true, state: before };
  await trustedClick(tabId, nut.x, nut.y);
  let res = await choBangShopDoi(tabId, before, NHIP_PHAN_TRANG_SHOP.choDoiTrangMs, daHuy);

  for (let lai = 0; res.status !== "changed" && res.status !== "verify" && res.status !== "cancelled" && lai < NHIP_PHAN_TRANG_SHOP.soLanBamLai; lai++) {
    if (res.status === "loading" || res.status === "pagerJumped") {
      // Cú bấm đầu đã ăn (hoặc bảng đang tải) — CẤM bấm lại kẻo nhảy cóc 2 trang; chỉ chờ thêm 1 nhịp.
      res = await choBangShopDoi(tabId, before, NHIP_PHAN_TRANG_SHOP.choDoiTrangMs, daHuy);
      break;
    }
    const nut2 = await timNutPagerHaiNhip(tabId, pageFunc, args, daHuy);
    if (daHuy && daHuy()) return { ok: false, cancelled: true };
    if (!nut2) break;
    if (nut2.alreadyActive) {
      res = await choBangShopDoi(tabId, before, NHIP_PHAN_TRANG_SHOP.choDoiTrangMs, daHuy);
      break;
    }
    await trustedClick(tabId, nut2.x, nut2.y);
    res = await choBangShopDoi(tabId, before, NHIP_PHAN_TRANG_SHOP.choDoiTrangMs, daHuy);
  }

  if (res.status === "cancelled") return { ok: false, cancelled: true };
  if (res.status === "verify") return { ok: false, verify: true, url: res.url };
  if (res.status === "changed") {
    if (NHIP_PHAN_TRANG_SHOP.nghiSauLatMs > 0) await sleep(NHIP_PHAN_TRANG_SHOP.nghiSauLatMs);
    if (daHuy && daHuy()) return { ok: false, cancelled: true };
    return { ok: true, state: res.state };
  }
  return { ok: false, stuck: true, state: res.state };
}

// Đưa bảng chọn shop về TRANG 1 (ưu tiên bấm thẳng nút số "1"; đường lui bấm Prev tới khi hết).
async function veTrangMotPicker(tabId, daHuy) {
  const st = await docTrangThaiPicker(tabId);
  if (!st || !st.hasPager || st.activePage === "1") return { ok: true, alreadyFirst: true, state: st };
  const bam1 = await bamNutPagerVaChoDoi(tabId, pageLocateShopPagerPage, [1], daHuy);
  if (bam1.cancelled || bam1.verify || bam1.ok) return bam1;
  if (!bam1.noButton) return bam1; // thấy nút "1" nhưng kẹt

  // Đường lui: không có nút số "1" (pager chỉ có mũi tên Prev/Next) → bấm Prev tới khi tắt.
  let daBam = false;
  let lastState = st;
  for (let i = 0; i < MAX_SHOP_PAGES; i++) {
    if (daHuy && daHuy()) return { ok: false, cancelled: true };
    const prev = await bamNutPagerVaChoDoi(tabId, pageLocateShopPagerPrev, [], daHuy);
    if (prev.cancelled || prev.verify) return prev;
    if (prev.noButton) return { ok: true, alreadyFirst: !daBam, state: lastState };
    if (!prev.ok) return prev;
    daBam = true;
    lastState = prev.state;
    if (lastState && lastState.activePage === "1") return { ok: true, state: lastState };
  }
  return { ok: false, stuck: true, state: lastState };
}

// Đọc danh sách shop (hỗ trợ phân trang: quét lần lượt từ trang 1 tới trang cuối, gộp bỏ trùng, lưu gợi ý
// trang vào `ctx.shopPageMap`, rồi best-effort về lại trang 1). Trang đơn không có pager → giữ nguyên tốc độ cũ.
export async function doReadShopList(direct) {
  if (direct === true) { await doReadShopListDirect(); return; }
  if (!(await ensureListTab(BANHANG_HOSTS))) { send({ action: "error", message: "chưa thấy tab /portal/shop — SW thấy các tab: [" + ctx.lastTabUrls.join(" | ") + "]" }); return; }
  // Poll chờ bảng shop render (tr[data-row-key]) — production chờ tới ~20s; ở đây 15s. Đọc một phát dễ trúng lúc
  // bảng CHƯA render → 0 shop.
  const deadline = Date.now() + 15000;
  let firstArr = [];
  while (Date.now() < deadline) {
    const u = await urlCuaTab(ctx.listTabId);
    if (/\/verify/i.test(u)) { send({ action: "captcha", message: u }); return; }
    let json = "[]";
    try { json = (await execInTab(ctx.listTabId, pageScanShopList, [])) || "[]"; } catch (e) { json = "[]"; }
    try { firstArr = JSON.parse(json) || []; } catch (e) { firstArr = []; }
    if (firstArr.length > 0) break;
    await sleep(500);
  }
  if (firstArr.length === 0) {
    send({ action: "pageData", kind: "shopList", data: "[]", complete: false });
    return;
  }

  // Chỉ `true` khi quét trọn từ trang 1 tới trang cuối (nút Next disabled / không có pager).
  // Nếu lật trang trượt, không về được trang 1, trùng dấu trang hoặc chạm trần trang → `false`
  // để C# biết danh sách bị thiếu và KHÔNG xoá nhầm các shop nằm ở trang chưa đọc.
  let duDanhSach = true;

  // Nếu picker đang đứng sẵn ở trang > 1 (vd: đọc lại list giữa chừng) → về trang 1 TRƯỚC để quét đủ 1 → cuối.
  const initState = await docTrangThaiPicker(ctx.listTabId);
  if (initState && initState.hasPager && initState.activePage && initState.activePage !== "1") {
    const ve1 = await veTrangMotPicker(ctx.listTabId);
    if (ve1.verify) { send({ action: "captcha", message: ve1.url || "" }); return; }
    if (ve1.ok) {
      let a1 = [];
      try {
        const j1 = (await execInTab(ctx.listTabId, pageScanShopList, [])) || "[]";
        a1 = JSON.parse(j1) || [];
      } catch (e) { a1 = []; }
      if (a1.length > 0) firstArr = a1;
      else duDanhSach = false;
    } else {
      duDanhSach = false;
    }
  }

  const all = [];
  const seen = new Set();
  const pageMap = {};
  const visitedSigs = new Set();
  let pageNo = 1;

  const ghiTrang = (arr, trangSo) => {
    for (const s of arr) {
      if (!s) continue;
      const k = String(s.rowKey || "").trim();
      if (k) {
        if (seen.has(k)) continue;
        seen.add(k);
        pageMap[k] = trangSo;
      }
      all.push(s);
    }
  };

  ghiTrang(firstArr, 1);
  const st1 = await docTrangThaiPicker(ctx.listTabId);
  if (st1 && st1.rowSig) visitedSigs.add(st1.rowSig);

  let daLatTrang = false;
  while (pageNo < MAX_SHOP_PAGES) {
    let lat = await bamNutPagerVaChoDoi(ctx.listTabId, pageLocateShopPagerNext, []);
    if (lat.verify) { send({ action: "captcha", message: lat.url || "" }); return; }
    if (lat.noButton) break; // không có pager hoặc nút trang sau đã disabled → hết trang THẬT
    if (!lat.ok) {
      const uSau = await urlCuaTab(ctx.listTabId);
      if (/\/verify/i.test(uSau)) { send({ action: "captcha", message: uSau }); return; }
      const stSau = await docTrangThaiPicker(ctx.listTabId);
      if (stSau && !stSau.loading && (!stSau.activePage || stSau.activePage === String(pageNo))) {
        const latSo = await bamNutPagerVaChoDoi(ctx.listTabId, pageLocateShopPagerPage, [pageNo + 1]);
        if (latSo.verify) { send({ action: "captcha", message: latSo.url || "" }); return; }
        if (latSo.ok) lat = latSo;
      }
    }
    if (!lat.ok) {
      duDanhSach = false;
      let dump = "";
      try { dump = (await execInTab(ctx.listTabId, pageDumpShopPager, [600])) || ""; } catch (e) {}
      send({
        action: "progress",
        message: "đọc bảng shop: lật sang trang " + (pageNo + 1) + " trượt — dừng ở " + pageNo + " trang (" + all.length + " shop)." + (dump ? " Pager: " + dump : ""),
      });
      break;
    }
    daLatTrang = true;
    const sigMoi = lat.state && lat.state.rowSig ? lat.state.rowSig : "";
    if (sigMoi && visitedSigs.has(sigMoi)) {
      duDanhSach = false;
      send({
        action: "progress",
        message: "đọc bảng shop: trang " + (pageNo + 1) + " trùng dấu trang đã quét — dừng ở " + pageNo + " trang.",
      });
      break;
    }
    if (sigMoi) visitedSigs.add(sigMoi);
    pageNo++;
    let arr = [];
    try {
      const j = (await execInTab(ctx.listTabId, pageScanShopList, [])) || "[]";
      arr = JSON.parse(j) || [];
    } catch (e) { arr = []; }
    if (arr.length === 0) duDanhSach = false;
    ghiTrang(arr, pageNo);
  }

  if (pageNo >= MAX_SHOP_PAGES) {
    let conSau = null;
    try { conSau = await execInTab(ctx.listTabId, pageLocateShopPagerNext, []); } catch (e) { conSau = null; }
    if (conSau) {
      duDanhSach = false;
      send({
        action: "progress",
        message: "đọc bảng shop: chạm trần " + MAX_SHOP_PAGES + " trang (" + all.length + " shop) mà vẫn còn trang sau — kiểm tra lại giới hạn.",
      });
    }
  }

  ctx.shopPageMap = pageMap;
  try { chrome.storage.session.set({ shopPageMap: pageMap }); } catch (e) {}

  if (daLatTrang) {
    send({
      action: "progress",
      message: "đọc bảng shop: " + all.length + " shop qua " + pageNo + " trang.",
    });
    // Best-effort về lại trang 1 để shop đầu tiên (hoặc người dùng Mở list shop) thấy ngay trang 1.
    const ve1 = await veTrangMotPicker(ctx.listTabId);
    if (ve1.verify) { send({ action: "captcha", message: ve1.url || "" }); return; }
  }

  send({ action: "pageData", kind: "shopList", data: JSON.stringify(all), complete: duDanhSach });
}

// Nút "Mở list shop" (C#): NHẢ chrome.debugger khỏi tab picker rồi thôi. Chạy ở nước cờ CUỐI của lượt đó —
// C# đọc xong danh sách shop, buông cửa sổ lại cho người dùng thao tác tay và đóng luôn kênh WS. Lượt "Mở shop" (Product
// Man nhờ app check đơn) còn dùng lệnh này HAI lần: một lần sau khi đọc picker (như "Mở list shop") rồi MỘT lần nữa sau
// khi đã bấm "Chi tiết" mở tab shop — lúc đó chrome.debugger đang gắn ở TAB SHOP (`ensureDbg(shopTabId)` đã nhả tab picker
// khi chuyển tab), nên lệnh phải nhả CẢ tab shop, không chỉ `listTabId`.
//
// Vì sao cần: `gotoSellerCentre` attach debugger vào tab picker (ensureDbg) và CỐ Ý không detach — giữ attach
// xuyên suốt thì cú click trusted không trượt. Nhưng cửa sổ để lại cho NGƯỜI DÙNG mà còn đeo banner "Brave đang
// gỡ lỗi trình duyệt này" thì vừa chướng vừa dễ bị bấm nhầm "Huỷ".
//
// KHÔNG gửi phản hồi: phía C# cố ý không Arm chặng nào cho lệnh này (best-effort, nghỉ 300ms rồi đi tiếp).
//
// Chuỗi lệnh C# gửi của "Mở list shop" KHÔNG đổi ([readShopList, detachDebugger]); chỉ phần việc BÊN TRONG lệnh này rộng ra:
//  · nhả thêm `shopTabId` (nếu có và khác picker) — "Mở list shop" không có tab shop nên hành vi y như cũ;
//  · XOÁ trí nhớ `_dbgTab` của dbg-input.js bằng `ensureDbg(null)` (chrome.debugger.onDetach chỉ bắn khi TRÌNH DUYỆT tự ngắt, không
//    bắn cho lượt detach chủ động). Trước đây bỏ qua vì đây là lệnh CUỐI của phiên; nay "Mở shop" còn bấm "Chi tiết" (trusted click)
//    SAU lệnh này: để sót thì `ensureDbg(tabPicker)` tưởng còn attach, bỏ qua attach, và cú click trượt "debugger is not attached".
//    Gọi `ensureDbg(null)` kể cả khi đã nhả tay cũng vô hại (nhả thừa chỉ ghi `lastError`).
export async function doDetachDebugger() {
  heBoMo++;                       // bỏ mọi openShopDetail còn bay — xem THẾ HỆ ở trên
  await choLenhMoCuThoi();        // Z2: nhả SAU khi lệnh cũ đã thôi hẳn (nó còn có thể đang attach / canh tab lỡ mở); không có lệnh cũ ⇒ không chờ
  const ids = [];
  if (ctx.listTabId != null) { ids.push(ctx.listTabId); }
  if (ctx.shopTabId != null && ctx.shopTabId !== ctx.listTabId) { ids.push(ctx.shopTabId); }
  for (const tabId of ids) {
    try { await dbgDetach({ tabId }); } catch (e) {}
  }
  await nhaDebugger();
}

// "Mở shop" (C#): TÔ SÁNG dòng shop `rowKey` trên picker — đường lui khi app KHÔNG bấm được "Chi tiết" (hết giờ / không thấy nút).
// Về picker (điều hướng lại nếu đã lệch), dọn tab shop mồ côi, cuộn tới dòng + viền + nền nổi bật (CHỈ CSS, xem
// `pageHighlightShopRow`) rồi trả `pageData kind:"shopHighlighted" {ok, reason?}`. KHÔNG bấm gì, KHÔNG attach debugger, KHÔNG BAO GIỜ
// gửi `error` (một gói `error` fault chặng đang chờ — ở đây mọi hỏng hóc là `ok:false` để C# đóng lượt bằng `at-picker`).
// Rơi /verify thì gửi `captcha` như mọi lệnh cấp shop khác.
export const NHIP_TO_SANG = { choDongMs: 10000, nhipMs: 500 };

export async function doHighlightShopRow(rowKey) {
  heBoMo++;                       // bỏ mọi openShopDetail còn bay — xem THẾ HỆ ở trên
  // Z2: CHỜ lệnh cũ thôi hẳn (gồm nhịp canh tab mở muộn + đóng tab nó lỡ mở) RỒI MỚI tô sáng và trả kết quả. C# chỉ giao cửa sổ cho người dùng SAU khi nhận kết quả này, nên từ đó
  // không còn ai đóng tab hộ — một tab người dùng tự mở bằng "Chi tiết" sau đó không bị lệnh cũ đóng nhầm. Không có lệnh cũ ⇒ không chờ thêm.
  await choLenhMoCuThoi();
  const tra = (ok, reason) => send({ action: "pageData", kind: "shopHighlighted", data: { ok: ok === true, reason: reason || null } });
  try {
    const key = String(rowKey == null ? "" : rowKey).replace(/[^0-9A-Za-z_.:-]/g, "");
    if (!key) { tra(false, "thiếu mã dòng shop"); return; }
    if (!(await ensureListTab(BANHANG_HOSTS))) { tra(false, "chưa thấy tab /portal/shop"); return; }
    const pk = await ensureShopPicker(ctx.listTabId);
    if (pk === "verify") { send({ action: "captcha", message: "rơi trang verify khi về picker để tô sáng shop" }); return; }
    if (pk !== "ok") { tra(false, "không về được picker /portal/shop"); return; }
    await donTabShopMoCoi();
    const dl = Date.now() + NHIP_TO_SANG.choDongMs;
    let ok = false;
    for (;;) {
      try { ok = (await execInTab(ctx.listTabId, pageHighlightShopRow, [key])) === true; } catch (e) { ok = false; }
      if (ok || Date.now() + NHIP_TO_SANG.nhipMs >= dl) break;
      await sleep(NHIP_TO_SANG.nhipMs);
    }
    tra(ok, ok ? null : "không thấy dòng shop " + key + " trên picker");
  } catch (e) {
    tra(false, String((e && e.message) || e));
  }
}

// GĐ1: đọc số "Chờ Lấy Hàng". KHÔNG lùi về tab picker khi mất shopTabId — cùng luật `orderTabIdStrict`
// (core.js): trên tab picker thì hoặc treo 8s rồi trả null (che mất chẩn đoán), hoặc tệ hơn là đọc số của shop
// sticky SAI. Thà bỏ lượt: C# nhận `error` → fault chặng ToShip → shop ghi lỗi, vòng sau chạy lại từ đầu shop.
export async function doReadToShip() {
  const tabId = ctx.shopTabId;
  if (tabId == null) { send({ action: "error", message: LOI_MAT_TAB_SHOP }); return; }
  const deadline = Date.now() + 8000;
  let raw = null;
  while (Date.now() < deadline) {
    try { raw = await execInTab(tabId, pageReadToShip, []); } catch (e) { raw = null; }
    if (raw != null) break;
    await sleep(400);
  }
  send({ action: "pageData", kind: "toShip", data: raw });
}

/// HAI THẾ HỆ của lệnh `openShopDetail` (nhánh subaccount):
///  · `heMoMoi` — tăng ở MỖI `openShopDetail` mới. Lệnh cũ thấy nó đã đổi = "bị lệnh mở MỚI thay": thôi NGAY và LẶNG (không click, không canh tab, không đóng tab, không nhả debugger, không đụng
///    `shopTabId`/`listTabId`, không gửi gì) — mọi thứ đó giờ thuộc về lệnh mới; lệnh cũ mà động vào là đóng nhầm tab / nhả nhầm debugger của chính lệnh mới (phản biện vòng 2, ca "lệnh B tới khi A còn chờ tab").
///  · `heBoMo` — tăng ở `highlightShopRow` và `detachDebugger`: C# đã hết hạn chờ và đang giao cửa sổ cho người dùng. Lệnh mở cũ thấy nó đổi = "bị BỎ": không click / attach nữa, dọn phần nó lỡ gây ra (nhả
///    debugger, đóng tab lỡ mở trong nhịp canh ngắn) rồi thôi — còn `highlightShopRow`/`detachDebugger` CHỜ lệnh cũ thôi hẳn (`choLenhMoCuThoi`) trước khi làm việc của mình / trả kết quả.
/// Ca thật của phản biện "Mở shop": C# hết hạn chờ (`ChoChang.Detail` 45s < tổng hạn phía extension ~75s) rồi gửi `highlightShopRow` + `detachDebugger`, mà `openShopDetail` cũ vẫn đang chạy và VẪN bấm "Chi tiết" + gắn
/// debugger lên tab shop SAU KHI người dùng đã được giao cửa sổ; bản vá đầu (chỉ một bộ đếm, không chờ) lại để lệnh cũ canh tab thêm ~4 giây SAU khi đã giao cửa sổ — đủ để đóng nhầm tab "Chi tiết" mà người dùng vừa tự bấm.
/// Handler lệnh không được await tuần tự (xem background.js) nên các lệnh chen nhau được. Vòng check đơn KHÔNG đổi chuỗi lệnh: nó chỉ gửi `openShopDetail` tuần tự (mỗi lệnh chỉ thay lệnh trước đã xong), không bao giờ gửi
/// `highlightShopRow`/`detachDebugger`.
let heMoMoi = 0;
let heBoMo = 0;

/// Các `openShopDetail` (nhánh subaccount) ĐANG chạy — mỗi lệnh là một Promise hoàn tất ở lối ra thật của nó (kể cả nhịp canh tab mở muộn).
const lenhMoDangChay = new Set();

/// Thời gian (ms) `openShopDetail` ĐÃ BỊ BỎ còn canh tab shop mở muộn để đóng nó (click đã bay đi trước lúc bị bỏ); và TRẦN (ms) mà `highlightShopRow`/`detachDebugger` chờ lệnh cũ thôi hẳn.
/// Gom object để test rút ngắn; production không đổi. ⚠ Trần chờ + hạn tô sáng của extension (`NHIP_PICKER.tongMs` + `NHIP_TO_SANG.choDongMs`) PHẢI nhỏ hơn hạn chặng tô sáng phía C#
/// (`OrdersBridgeChannel.ChoChang.HighlightShop` = 60s), nếu không C# bỏ cuộc trước khi extension kịp trả kết quả — có test khoá ba số này.
export const NHIP_HUY_MO = { canhTabMuonMs: 4000, choLenhCuToiDaMs: 10000 };

/// Chờ MỌI `openShopDetail` cũ thôi hẳn, tối đa `NHIP_HUY_MO.choLenhCuToiDaMs`. Không có lệnh cũ ⇒ trả NGAY (không chậm thêm một nhịp nào). Hết trần mà lệnh cũ vẫn chưa thôi (nó kẹt trong một await dài, vd
/// `ensureShopPicker`) thì đi tiếp: mọi bước còn lại của nó đều bị chặn bởi `cu()` nên không click/attach nữa.
async function choLenhMoCuThoi() {
  if (lenhMoDangChay.size === 0) { return; }
  let hen;
  const tran = new Promise((r) => { hen = setTimeout(r, NHIP_HUY_MO.choLenhCuToiDaMs); });
  try { await Promise.race([Promise.all([...lenhMoDangChay]), tran]); } finally { clearTimeout(hen); }
}

// GĐ1: mở "Chi tiết" shop đầu bằng trusted click, theo tab shop mới.
export async function openShopDetail(shopId, direct) {
  if (direct === true) { await openShopDetailDirect(shopId); return; }
  // Đăng ký + tăng thế hệ ĐỒNG BỘ, trước mọi await: `choLenhMoCuThoi` của một lệnh tới ngay sau phải thấy lệnh này.
  let xong; const dangChay = new Promise((r) => { xong = r; });
  lenhMoDangChay.add(dangChay);
  const mo = ++heMoMoi;
  try { await moChiTietThuong(shopId, mo, heBoMo); } finally { lenhMoDangChay.delete(dangChay); xong(); }
}

// Tìm + cuộn tới nút "Chi tiết" của `shopId` trên bảng chọn shop (có phân trang).
//  1) Kiểm NGAY trên trang hiện tại (0 nhịp lật khi chạy tuần tự các shop cùng trang).
//  2) Không có pager (1 trang đơn) → poll tới `choDongTrangHienTaiMs` như cũ.
//  3) Có pager → nhảy nhanh theo gợi ý `ctx.shopPageMap[shopId]`, rồi quét tiến bằng Next, cuối cùng vòng về
//     trang 1 quét các trang chưa ghé (mỗi trang ghé tối đa MỘT lần nhờ `visitedSigs`).
async function timVaCuonToiShopTrenPicker(tabId, shopId, cu) {
  let scrolled = false;
  try { scrolled = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { scrolled = false; }
  if (scrolled) return { found: true, pagesChecked: 1 };
  if (cu()) return { found: false, cancelled: true, pagesChecked: 1 };

  const st = await docTrangThaiPicker(tabId);
  if (!st || !st.hasPager) {
    const rowDeadline = Date.now() + NHIP_PHAN_TRANG_SHOP.choDongTrangHienTaiMs;
    while (Date.now() < rowDeadline && !cu()) {
      await sleep(500);
      if (cu()) break;
      try { scrolled = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { scrolled = false; }
      if (scrolled) return { found: true, pagesChecked: 1 };
    }
    return { found: false, cancelled: cu(), pagesChecked: 1 };
  }

  // Có pager: chờ ngắn trang hiện tại lắng (nếu dòng vừa kịp render), rồi mới lật trang.
  if (NHIP_PHAN_TRANG_SHOP.choDongKhiCoPagerMs > 0) {
    const shortDl = Date.now() + NHIP_PHAN_TRANG_SHOP.choDongKhiCoPagerMs;
    while (Date.now() < shortDl && !cu()) {
      await sleep(Math.min(300, NHIP_PHAN_TRANG_SHOP.choDongKhiCoPagerMs));
      if (cu()) break;
      try { scrolled = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { scrolled = false; }
      if (scrolled) return { found: true, pagesChecked: 1 };
    }
  }
  if (cu()) return { found: false, cancelled: true, pagesChecked: 1 };

  const curSt = (await docTrangThaiPicker(tabId)) || st;
  const visitedSigs = new Set();
  if (curSt && curSt.rowSig) visitedSigs.add(curSt.rowSig);
  let pagesChecked = 1;

  const capNhatBanDo = (state) => {
    if (!state || !/^\d+$/.test(state.activePage || "")) return;
    if (!ctx.shopPageMap || typeof ctx.shopPageMap !== "object") ctx.shopPageMap = {};
    ctx.shopPageMap[shopId] = Number(state.activePage);
    try { chrome.storage.session.set({ shopPageMap: ctx.shopPageMap }); } catch (e) {}
  };

  // Bước A: nhảy nhanh theo gợi ý trang từ lần `readShopList` gần nhất (nếu khác trang đang đứng).
  const hintPage = ctx.shopPageMap && Number(ctx.shopPageMap[shopId]);
  if (Number.isInteger(hintPage) && hintPage >= 1 && String(hintPage) !== (curSt && curSt.activePage)) {
    const nhay = await bamNutPagerVaChoDoi(tabId, pageLocateShopPagerPage, [hintPage], cu);
    if (nhay.cancelled || cu()) return { found: false, cancelled: true, pagesChecked };
    if (nhay.verify) return { found: false, verify: true, url: nhay.url, pagesChecked };
    if (nhay.ok) {
      const sig = nhay.state && nhay.state.rowSig ? nhay.state.rowSig : "";
      if (!sig || !visitedSigs.has(sig)) {
        if (sig) visitedSigs.add(sig);
        pagesChecked++;
        let hit = false;
        try { hit = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { hit = false; }
        if (hit) { capNhatBanDo(nhay.state); return { found: true, pagesChecked }; }
      }
    }
  }

  // Bước B: quét tiến bằng Next từ trang đang đứng.
  while (pagesChecked < MAX_SHOP_PAGES && !cu()) {
    const lat = await bamNutPagerVaChoDoi(tabId, pageLocateShopPagerNext, [], cu);
    if (lat.cancelled || cu()) return { found: false, cancelled: true, pagesChecked };
    if (lat.verify) return { found: false, verify: true, url: lat.url, pagesChecked };
    if (!lat.ok) break;
    const sig = lat.state && lat.state.rowSig ? lat.state.rowSig : "";
    if (sig && visitedSigs.has(sig)) break;
    if (sig) visitedSigs.add(sig);
    pagesChecked++;
    let hit = false;
    try { hit = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { hit = false; }
    if (hit) { capNhatBanDo(lat.state); return { found: true, pagesChecked }; }
  }

  // Bước C: vòng về trang 1 để quét nốt các trang đứng trước điểm bắt đầu (thử lại cuối vòng / nhảy ngược).
  if (!cu() && pagesChecked < MAX_SHOP_PAGES) {
    const nowSt = await docTrangThaiPicker(tabId);
    if (nowSt && nowSt.activePage !== "1") {
      const ve1 = await veTrangMotPicker(tabId, cu);
      if (ve1.cancelled || cu()) return { found: false, cancelled: true, pagesChecked };
      if (ve1.verify) return { found: false, verify: true, url: ve1.url, pagesChecked };
      if (ve1.ok && !ve1.alreadyFirst) {
        const sig1 = ve1.state && ve1.state.rowSig ? ve1.state.rowSig : "";
        if (!sig1 || !visitedSigs.has(sig1)) {
          if (sig1) visitedSigs.add(sig1);
          pagesChecked++;
          let hit1 = false;
          try { hit1 = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { hit1 = false; }
          if (hit1) { capNhatBanDo(ve1.state); return { found: true, pagesChecked }; }
        }
        while (pagesChecked < MAX_SHOP_PAGES && !cu()) {
          const lat = await bamNutPagerVaChoDoi(tabId, pageLocateShopPagerNext, [], cu);
          if (lat.cancelled || cu()) return { found: false, cancelled: true, pagesChecked };
          if (lat.verify) return { found: false, verify: true, url: lat.url, pagesChecked };
          if (!lat.ok) break;
          const sig = lat.state && lat.state.rowSig ? lat.state.rowSig : "";
          if (sig && visitedSigs.has(sig)) break;
          if (sig) visitedSigs.add(sig);
          pagesChecked++;
          let hit = false;
          try { hit = (await execInTab(tabId, pageScrollDetailIntoView, [shopId])) === true; } catch (e) { hit = false; }
          if (hit) { capNhatBanDo(lat.state); return { found: true, pagesChecked }; }
        }
      }
    }
  }

  return { found: false, cancelled: cu(), pagesChecked };
}

async function moChiTietThuong(shopId, mo, boMoc) {
  const thay = () => mo !== heMoMoi;                             // một openShopDetail MỚI đã thay lệnh này ⇒ thôi LẶNG, không động vào gì
  const cu = () => thay() || boMoc !== heBoMo;                   // lệnh này đã bị thay / bị bỏ
  const guiLoi = (message) => { if (!cu()) send({ action: "error", message }); };
  if (!(await ensureListTab(BANHANG_HOSTS))) { guiLoi("chưa thấy tab /portal/shop — SW thấy các tab: [" + ctx.lastTabUrls.join(" | ") + "]"); return; }
  if (cu()) return;

  // Sau thời gian NGHỈ giữa shop (3–5'), picker có thể đã drift: sticky-redirect về trang đơn của shop trước,
  // tự refresh, hoặc bảng chưa render lại. ĐẢM BẢO về /portal/shop + bảng shop có dòng TRƯỚC khi tìm dòng shopId.
  const pk = await ensureShopPicker(ctx.listTabId);
  if (cu()) return;
  if (pk === "verify") { send({ action: "captcha", message: "rơi trang verify khi mở lại picker shop" }); return; }

  await donTabShopMoCoi();
  if (cu()) return;

  // Tìm ĐÚNG dòng shopId — trước hết trên trang hiện tại (0 nhịp lật khi chạy tuần tự trong cùng trang),
  // nếu không có và bảng có phân trang thì nhảy nhanh theo gợi ý `ctx.shopPageMap[shopId]` rồi quét lần lượt
  // các trang còn lại (có vòng về trang 1 cho ca thử lại cuối vòng / nhảy ngược).
  const tim = await timVaCuonToiShopTrenPicker(ctx.listTabId, shopId, cu);
  if (cu() || tim.cancelled) return;
  if (tim.verify) { send({ action: "captcha", message: tim.url || "rơi trang verify khi lật trang tìm shop" }); return; }
  if (!tim.found) {
    guiLoi("không thấy nút Chi tiết của shop " + shopId + (tim.pagesChecked > 1 ? " (đã tìm qua " + tim.pagesChecked + " trang)" : ""));
    return;
  }
  await sleep(350);
  if (cu()) return;
  const c = await execInTab(ctx.listTabId, pageLocateDetailRect, [shopId]);
  if (cu()) return;
  if (!c) { guiLoi("không đọc được toạ độ nút Chi tiết"); return; }

  // Chụp tập tab banhang NGAY trước khi click (sau ensureShopPicker) để phát hiện tab shop MỚI mở.
  const before = (await chrome.tabs.query({ url: "https://banhang.shopee.vn/*" })).map((t) => t.id);
  // KIỂM NGAY TRƯỚC KHI CLICK: sau `highlightShopRow`/`detachDebugger` cửa sổ là của người dùng — một cú click trusted lúc này là bấm hộ họ (và attach lại debugger).
  if (cu()) return;
  await trustedClick(ctx.listTabId, c.x, c.y);

  const deadline = Date.now() + 30000;
  let found = null;
  let huyLuc = null;   // lúc ta phát hiện lệnh đã bị bỏ SAU khi click đã bay đi
  while (Date.now() < deadline) {
    if (thay()) { return; }   // lệnh mở MỚI đã tiếp quản (tab, debugger, shopTabId là của nó): thôi ngay, không canh, không đóng
    // Click ĐÃ bay đi thì tab shop vẫn sẽ mở (muộn) dù lệnh đã bị bỏ: canh thêm một nhịp NGẮN chỉ để ĐÓNG nó, rồi thôi.
    if (cu() && huyLuc === null) { huyLuc = Date.now(); }
    if (huyLuc !== null && Date.now() - huyLuc >= NHIP_HUY_MO.canhTabMuonMs) { break; }
    const tabs = await chrome.tabs.query({ url: "https://banhang.shopee.vn/*" });
    const cand = tabs.find((t) => before.indexOf(t.id) === -1);
    if (cand) { found = cand; break; }
    try {
      const lt = await chrome.tabs.get(ctx.listTabId);
      if (lt && lt.url && lt.url.indexOf("/portal/shop") === -1) { found = lt; break; }
    } catch (e) {}
    await sleep(500);
  }
  if (thay()) { return; }
  if (cu()) { await dongTabLoMo(found); return; }
  if (!found) {
    // Chụp LẠI toàn bộ tab ngay tại đây (không dùng lại ảnh chụp cũ của `ensureListTab`: hàm đó chỉ query khi
    // `listTabId` đã chết, nên `ctx.lastTabUrls` có thể là ảnh của vài phút trước — bằng chứng cũ còn tệ hơn
    // không có). Đây là mảnh còn thiếu để chốt cơ chế: 18 lần lỗi này mà không lần nào biết lúc đó có những tab
    // nào, tab picker đang đứng ở URL gì, có tab shop mồ côi nào không.
    try {
      const all = await chrome.tabs.query({});
      ctx.lastTabUrls = all.map((t) => t.url || t.pendingUrl || "").filter(Boolean);
    } catch (e) {}
    guiLoi("chờ 30s chưa thấy tab shop mở — SW thấy các tab: [" + ctx.lastTabUrls.join(" | ") + "]");
    return;
  }
  // Tới đây KHÔNG có await nào kể từ lần kiểm `cu()` ngay sau vòng chờ ở trên (nhánh `!found` đã return) ⇒ lệnh chưa bị bỏ: ghi nhớ + attach debugger lên tab shop an toàn.
  nhoTabShop(found.id);
  // Tab shop VỪA mở, trang chưa load xong — đây là lúc duy nhất chặn kịp SDK chat trước khi nó chạy.
  await ensureDbg(ctx.shopTabId);
  // `detachDebugger` có thể chen vào GIỮA lúc attach đang bay (nhả xong rồi attach mới hạ cánh): vòng chờ tải dưới đây thoát ngay vì `!cu()`, và kiểm `cu()` sau nó nhả lại + đóng tab.

  const loadDeadline = Date.now() + 15000;
  let url = found.url || "";
  while (Date.now() < loadDeadline && !cu()) {
    try {
      const t = await chrome.tabs.get(ctx.shopTabId);
      url = t.url || url;
      if (t.status === "complete") break;
    } catch (e) { break; }
    await sleep(400);
  }

  if (thay()) { return; }
  if (cu()) { await dongTabLoMo(found); return; }
  if (/\/verify/i.test(url)) { send({ action: "captcha", message: url }); return; }
  send({ action: "shopOpened" });
}

/// `openShopDetail` đã bị bỏ mà tab shop VẪN lỡ mở (hoặc đã attach): nhả debugger, quên tab, ĐÓNG tab đó — trừ khi nó chính là tab picker (shop mở cùng tab: để nguyên cho người dùng).
async function dongTabLoMo(tab) {
  if (!tab || tab.id == null) return;
  try { await nhaDebugger(); } catch (e) {}
  if (ctx.shopTabId === tab.id) { nhoTabShop(null); }
  if (tab.id === ctx.listTabId) return;
  try { await chrome.tabs.remove(tab.id); } catch (e) {}
}

// ===== Kiểu tài khoản "VÀO THẲNG banhang" (`direct:true`) =====================================================
// Người dùng TỰ đăng nhập trên banhang.shopee.vn (app không điền gì); đăng nhập xong thì tab đó ĐÃ là trang của
// shop — không có trang chọn shop. Nên: danh sách shop = 1 shop đọc từ API shop_info; "mở shop" = dùng luôn tab đang
// đứng (listTabId == shopTabId, hợp lệ theo `orderTabIdStrict`); "đóng tab shop" = điều hướng về trang chủ (tab này là
// tab DUY NHẤT — đóng nó là mất trình duyệt). Mọi lệnh cấp đơn phía sau (prepare/pickup/returns…) chạy y như cũ trên
// ctx.shopTabId.
//
// ⚠ Việc kiểm "shop đang đăng nhập có ĐÚNG shop của tài khoản không" KHÔNG nằm ở đây: extension không biết shop_id đã
// lưu, và `shopId` C# gửi xuống `openShopDetail` lấy từ chính lần đọc shop_info vừa rồi nên so nó ở đây là so một thứ
// với chính nó. C# đối chiếu với `account_shops.shop_id` ngay sau `readShopList` (VaoThangBanHang.QuyetDinhShopVaoThang).

/// Các nhịp/hạn của nhánh direct (ms), gom về MỘT object để test rút ngắn được mà không đụng hằng production.
/// ⚠ Giá trị production phải NHỎ HƠN hạn chặng tương ứng phía C# (OrdersBridgeChannel.ChoChang): docShopListMs 15s <
/// ShopList 30s · moShopMs 12s + điều hướng 15s < Detail 45s · dongShopMs 10s + điều hướng 12s < CloseShop 30s.
export const NHIP_DIRECT = {
  doDangNhapMs: 3000,        // nhịp dò shop_info trong lúc CHỜ ĐĂNG NHẬP — API nhẹ, chính Seller Centre cũng tự gọi nó
  baoChoMs: 30000,           // giãn cách hai gói `progress`/`loginWait` "đang chờ đăng nhập" (chỉ để log + lý do cuối)
  toiThieuLatMs: 5000,       // kẹp dưới của `waitMs` (lệnh gotoSellerHome)
  toiDaLatMs: 20 * 60 * 1000, // kẹp trên — dây bảo hiểm; C# gửi lát 60s nên không bao giờ chạm
  docShopListMs: 15000, docShopListNhipMs: 1500,
  moShopMs: 12000, moShopNhipMs: 2000, moShopDieuHuongMs: 15000,
  dongShopMs: 10000, dongShopNhipMs: 2000, dongShopDieuHuongMs: 12000,
};

/// THẾ HỆ của lệnh gotoSellerHome: C# gửi lại lệnh mỗi lát (xem OrdersBridgeChannel.ChoChang.LatChoDangNhapTay) nên
/// lệnh mới phải THAY lệnh cũ, nếu không hai vòng dò chạy song song và cùng gửi `atSellerCentre`.
let theHeChoDangNhap = 0;
let lanBaoChoCuoi = 0;

/// SPC_CDS đọc bằng chrome.cookies (chắc hơn document.cookie nếu cookie HttpOnly). Không có quyền/không đọc được → ""
/// (page-func tự lùi về document.cookie).
async function docSpcCds() {
  try {
    if (!chrome.cookies) return "";
    const c = await chrome.cookies.get({ url: SELLER_HOME_URL, name: "SPC_CDS" });
    return (c && c.value) || "";
  } catch (e) { return ""; }
}

/// MỘT lượt đọc shop_info trên `tabId` → { ok, shopId, name } | { ok:false, reason }. Không ném.
async function docShopInfo(tabId) {
  const cds = await docSpcCds();
  try {
    const r = await execInTab(tabId, pageReadShopInfo, [cds]);
    return r && typeof r === "object" ? r : { ok: false, reason: "trang không trả kết quả" };
  } catch (e) {
    return { ok: false, reason: String((e && e.message) || e) };
  }
}

/// Dò shop_info tới khi ok hoặc hết `tongMs`. Luôn thử ít nhất MỘT lần.
async function doShopInfoDenKhiDuoc(tabId, tongMs, nhipMs) {
  const dl = Date.now() + tongMs;
  let r = await docShopInfo(tabId);
  while (!r.ok && Date.now() + nhipMs < dl) {
    await sleep(nhipMs);
    r = await docShopInfo(tabId);
  }
  return r;
}

async function urlCuaTab(tabId) {
  try { return (await chrome.tabs.get(tabId)).url || ""; } catch (e) { return ""; }
}

/// NHẢ chrome.debugger khỏi tab đang gắn VÀ xoá trí nhớ `_dbgTab` của dbg-input.js (hàm `dbgDetach` trần không xoá, và
/// onDetach không bắn cho lượt nhả chủ động — để sót thì `ensureDbg(tab)` lần sau tưởng còn attach và cú click trusted
/// trượt). `ensureDbg(null)` làm đúng cả hai: detach tab cũ, attach tab null thất bại (nuốt), ghi nhớ null.
async function nhaDebugger() { await ensureDbg(null); }

/// Trang chủ Seller Centre (dashboard có to-do box "Chờ lấy hàng") = banhang.shopee.vn, path "/".
function laTrangChuSeller(url) {
  try {
    const u = new URL(url);
    return u.hostname === "banhang.shopee.vn" && (u.pathname === "/" || u.pathname === "");
  } catch (e) { return false; }
}

/// URL của một trang mà NGƯỜI DÙNG CÒN ĐANG LÀM VIỆC: xác minh (/verify…), đăng nhập (/login, /signin). `shop_info` có thể
/// đã trả code 0 (phiên có cookie) trong lúc trang vẫn đứng ở đây — vd captcha/xác minh còn phải giải. Coi là "chưa xong".
function laTrangDangXacMinhHoacDangNhap(url) {
  try { return /\/(verify|login|signin|sign-in)(\/|$)/i.test(new URL(url).pathname); }
  catch (e) { return /\/(verify|login|signin)/i.test(String(url || "")); }
}

/// Tìm MỌI tab có URL thuộc banhang/accounts/subaccount, thử `shop_info` lần lượt (tab đang giữ vai listTabId đứng đầu) và lấy
/// tab ĐẦU TIÊN đã đăng nhập xong. Không bám một tab duy nhất: người dùng có thể đăng nhập ở một tab banhang KHÁC tab app mở
/// (mở link mới, "mở trong tab mới" ở trang đăng nhập…) — bám tab đầu là chờ uổng cả 15 phút.
/// Trả { tabId, info, url }: đã vào → info.ok; chưa → tabId = null và info = lý do của tab đáng nói nhất (ưu tiên tab
/// banhang, nơi `shop_info` mới có nghĩa).
async function timTabDaDangNhap() {
  let tabs = [];
  try { tabs = await chrome.tabs.query({}); } catch (e) { tabs = []; }
  ctx.lastTabUrls = tabs.map((t) => t.url || t.pendingUrl || "").filter(Boolean);
  const ungVien = tabs.filter((t) => {
    const u = t.url || t.pendingUrl || "";
    return SELLER_LOGIN_HOSTS.some((h) => u.indexOf(h) >= 0);
  });
  // tab đang giữ vai listTabId trước, rồi tab banhang, rồi phần còn lại — thứ tự chỉ ảnh hưởng LÝ DO hiển thị và tab thắng khi nhiều tab cùng ok.
  const diem = (t) => (t.id === ctx.listTabId ? 2 : 0) + ((t.url || t.pendingUrl || "").indexOf("banhang.shopee.vn") >= 0 ? 1 : 0);
  ungVien.sort((a, b) => diem(b) - diem(a));

  let lyDo = { ok: false, reason: "chưa thấy tab banhang/đăng nhập" };
  let urlLyDo = "";
  for (const t of ungVien) {
    const url = t.url || t.pendingUrl || "";
    let info = await docShopInfo(t.id);
    if (info.ok && laTrangDangXacMinhHoacDangNhap(url)) {
      info = { ok: false, reason: "shop_info đã ok nhưng tab còn ở trang xác minh/đăng nhập — chờ bạn làm xong" };
    }
    if (info.ok) return { tabId: t.id, info, url };
    if (urlLyDo === "") { lyDo = info; urlLyDo = url; }
  }
  return { tabId: null, info: lyDo, url: urlLyDo };
}

/// Báo lý do chưa vào được cho C# (gói `loginWait` — không hoàn tất chặng nào, chỉ để câu lỗi cuối nói được VÌ SAO) kèm một
/// dòng `progress` cho nhật ký.
function baoChoDangNhap(info, url) {
  const u = (url || "").split("?")[0];
  send({ action: "loginWait", reason: info.reason, url: u });
  send({ action: "progress", message: "đang chờ bạn đăng nhập banhang — shop_info chưa đọc được (" + info.reason + ") · tab: " + (u || "(không có)") });
}

// ĐỨNG CHỜ người dùng tự đăng nhập, tối đa `waitMs` rồi THÔI (KHÔNG gửi `error` khi hết lát — hết lát chỉ nghĩa là
// người dùng chưa gõ xong; C# gửi lát kế và tự báo lỗi khi cạn tổng hạn). Trong lúc chờ, trang đăng nhập / /verify /
// captcha là BÌNH THƯỜNG (người dùng đang tự làm): KHÔNG gửi `captcha`/`error` (một gói captcha làm app ĐÓNG Brave giữa
// lúc người dùng đang giải), KHÔNG attach chrome.debugger (đeo debugger lên tab đang đăng nhập là tự khai bot) — chỉ
// `loginWait`/`progress` thưa. Tab nào (kể cả tab mới) đăng nhập xong trước thì thắng (`timTabDaDangNhap`); tab còn đứng ở
// /verify hay trang đăng nhập thì CHƯA tính là xong dù shop_info đã ok.
// Vào được → đặt listTabId, attach debugger, gửi `atSellerCentre`.
export async function gotoSellerHome(waitMs) {
  const the = ++theHeChoDangNhap;
  const tongMs = Math.min(Math.max(Number(waitMs) || 0, NHIP_DIRECT.toiThieuLatMs), NHIP_DIRECT.toiDaLatMs);
  const dl = Date.now() + tongMs;
  let ket = { tabId: null, info: { ok: false, reason: "chưa dò" }, url: "" };
  while (Date.now() < dl && the === theHeChoDangNhap) {
    ket = await timTabDaDangNhap();
    if (ket.tabId != null) break;
    if (Date.now() - lanBaoChoCuoi >= NHIP_DIRECT.baoChoMs) {
      lanBaoChoCuoi = Date.now();
      baoChoDangNhap(ket.info, ket.url);
    }
    await sleep(NHIP_DIRECT.doDangNhapMs);
  }
  if (the !== theHeChoDangNhap) return;     // lệnh gotoSellerHome mới hơn đã thay vòng này
  if (ket.tabId == null) {                   // hết lát, chưa đăng nhập xong — C# gửi lát kế
    baoChoDangNhap(ket.info, ket.url);       // lý do MỚI NHẤT cho câu lỗi cuối của C# (nếu đây là lát chót)
    return;
  }

  const tabId = ket.tabId;
  ctx.listTabId = tabId;
  try { chrome.storage.session.set({ listTabId: tabId }); } catch (e) {}
  nhoTabShop(null);
  // THỨ TỰ: chờ trang nạp xong + kiểm /verify TRƯỚC, chỉ attach debugger khi CHẮC đã vào (đeo debugger lên tab đang giải
  // captcha là tự khai bot). Trang rơi vào /verify hoặc trang đăng nhập (đổi trang giữa chừng) → KHÔNG báo captcha: đây vẫn
  // là việc của người dùng; im lặng, C# gửi lát kế và vòng chờ dò lại.
  await waitForTabComplete(tabId, 15000);
  if (laTrangDangXacMinhHoacDangNhap(await urlCuaTab(tabId))) return;
  await ensureDbg(tabId);
  // Vừa attach thì trang nhảy sang /verify (hở rất hẹp nhưng có thật) → NHẢ debugger khỏi tab người dùng đang giải.
  if (laTrangDangXacMinhHoacDangNhap(await urlCuaTab(tabId))) { await nhaDebugger(); return; }
  send({ action: "progress", message: "đã vào banhang — shop_id=" + ket.info.shopId + (ket.info.name ? " (" + ket.info.name + ")" : "") });
  send({ action: "atSellerCentre" });
}

// readShopList direct: danh sách shop = ĐÚNG MỘT shop, đọc từ shop_info (poll ≤15s: trang vừa vào có thể chưa sẵn).
// Khuôn trả về GIỮ NGUYÊN khuôn bảng picker ([{rowKey,name,login}]) để C# dùng lại ParseShopListJson: rowKey = shop_id.
// `login` để rỗng — C# điền tên đăng nhập của tài khoản làm nhãn shop. Không đọc được → "[]" (C# báo lỗi rõ).
async function doReadShopListDirect() {
  const tabId = await ensureListTab(BANHANG_HOSTS);
  if (tabId == null) {
    send({ action: "error", message: "chưa thấy tab banhang để đọc shop_info — SW thấy các tab: [" + ctx.lastTabUrls.join(" | ") + "]" });
    return;
  }
  const info = await doShopInfoDenKhiDuoc(tabId, NHIP_DIRECT.docShopListMs, NHIP_DIRECT.docShopListNhipMs);
  if (!info.ok) {
    send({ action: "progress", message: "readShopList direct: shop_info chưa đọc được (" + info.reason + ")" });
  }
  const json = info.ok ? JSON.stringify([{ rowKey: info.shopId, name: info.name || "", login: "" }]) : "[]";
  send({ action: "pageData", kind: "shopList", data: json, complete: info.ok });
}

// openShopDetail direct: KHÔNG bấm gì. Tab đang đứng LÀ tab shop. Đảm bảo đứng ở trang chủ (dashboard — nơi readToShip
// đọc to-do box), đọc LẠI shop_info (đăng xuất giữa chừng thì báo lỗi) rồi ghi shopTabId = listTabId và gửi ĐÚNG tín hiệu
// `shopOpened` mà nhánh thường gửi. `shopId` C# yêu cầu chỉ được so như một lưới phụ (đổi tài khoản NGAY giữa hai lệnh);
// việc kiểm shop có đúng của tài khoản là của C# — xem ghi chú đầu khối. KHÔNG gọi donTabShopMoCoi: nó đóng mọi tab banhang
// khác listTabId/shopTabId, mà ở chế độ này chỉ còn ĐÚNG MỘT tab và mọi tab khác (vd tab phiếu đang mở) không phải của ta.
async function openShopDetailDirect(shopId) {
  const tabId = await ensureListTab(BANHANG_HOSTS);
  if (tabId == null) {
    send({ action: "error", message: "chưa thấy tab banhang — SW thấy các tab: [" + ctx.lastTabUrls.join(" | ") + "]" });
    return;
  }

  let url = await urlCuaTab(tabId);
  if (!laTrangChuSeller(url)) {
    try { await chrome.tabs.update(tabId, { url: SELLER_HOME_URL }); } catch (e) {}
    await waitForTabComplete(tabId, NHIP_DIRECT.moShopDieuHuongMs);
    url = await urlCuaTab(tabId);
  }
  if (/\/verify/i.test(url)) { send({ action: "captcha", message: url }); return; }

  const info = await doShopInfoDenKhiDuoc(tabId, NHIP_DIRECT.moShopMs, NHIP_DIRECT.moShopNhipMs);
  if (!info.ok) {
    send({ action: "error", message: "không đọc được shop_info ở tab banhang (" + info.reason + ") — có thể chưa đăng nhập / đã bị đăng xuất" });
    return;
  }
  if (String(info.shopId) !== String(shopId)) {
    send({ action: "error", message: "shop đang đăng nhập (" + info.shopId + ") khác shop yêu cầu (" + shopId + ")" });
    return;
  }

  ctx.listTabId = tabId;
  try { chrome.storage.session.set({ listTabId: tabId }); } catch (e) {}
  nhoTabShop(tabId);
  await ensureDbg(tabId);
  send({ action: "shopOpened" });
}

// closeShopTab direct: KHÔNG đóng tab (nó là tab DUY NHẤT). Điều hướng về trang chủ, chờ load, xác nhận shop_info còn ok
// rồi `shopTabClosed ok:true`. /verify → `captcha` như nhánh thường. Còn lại ok:false (C# xử như "mất picker": vòng một shop
// thì kết thúc êm, KHÔNG mở lại vô hạn). shopTabId về null NGAY từ đầu: không lệnh cấp đơn nào được chạy trên
// tab đang bị điều hướng; lượt openShopDetail kế sẽ ghi lại.
async function doCloseShopTabDirect(shopId) {
  nhoTabShop(null);
  const tabId = await ensureListTab(BANHANG_HOSTS);
  if (tabId == null) { send({ action: "shopTabClosed", ok: false }); return; }
  try { await chrome.tabs.update(tabId, { url: SELLER_HOME_URL }); } catch (e) { send({ action: "shopTabClosed", ok: false }); return; }
  await waitForTabComplete(tabId, NHIP_DIRECT.dongShopDieuHuongMs);
  const url = await urlCuaTab(tabId);
  if (/\/verify/i.test(url)) { send({ action: "captcha", message: url }); return; }
  const info = await doShopInfoDenKhiDuoc(tabId, NHIP_DIRECT.dongShopMs, NHIP_DIRECT.dongShopNhipMs);
  // Kiểm LẠI shop ở đúng chỗ vừa điều hướng về (C# gửi kèm shopId của shop đang chạy): shop_info đọc được mà KHÁC → đăng nhập
  // nhầm tài khoản giữa lúc chạy ⇒ `error` (không phải ok:false: đây không phải "không về được trang chủ"). Không có shopId
  // (bản C# cũ / lát cắt) thì như trước.
  if (info.ok === true && shopId && String(info.shopId) !== String(shopId)) {
    // ⚠ "khác shop đang chạy" là MỐC mà C# nhận diện (OrdersBridgeChannel.MocLoiKhacShopKhiDongTab, có test khoá khớp) để
    // dừng hẳn vòng thay vì gửi lại closeShopTab — đổi câu này thì phải đổi cả hằng bên C#.
    send({ action: "error", message: "về trang chủ nhưng shop đang đăng nhập (" + info.shopId + ") khác shop đang chạy (" + shopId + ")" });
    return;
  }
  send({ action: "shopTabClosed", ok: info.ok === true });
}
