// Test PHÂN TRANG bảng chọn shop (/portal/shop — đúng cấu trúc DOM thật của EDS React:
// `.eds-react-table-footer > .eds-react-pagination.eds-react-table-pagination > .eds-react-pagination-pager`,
// `button.eds-react-pagination-pager__button-prev/next` khoá bằng class `.disabled`, `li.eds-react-pagination-pager__page`
// mang `.active`):
//   · doReadShopList quét ĐỦ mọi trang (1 → cuối), bỏ trùng, lưu gợi ý `ctx.shopPageMap`, về lại trang 1;
//   · doReadShopList khi picker đang ở sẵn trang > 1 → về trang 1 trước rồi mới quét;
//   · chống nhảy cóc trên React (activePage đổi ngay nhưng bảng giữ hàng cũ chờ API);
//   · bấm lại 1 lần khi click trượt thật; captcha `/verify` giữa chừng;
//   · openShopDetail tuần tự qua nhiều trang (0 nhịp thừa cùng trang), nhảy ngược (thử lại cuối vòng / mất shopPageMap),
//     gợi ý lệch (shop đổi trang), shop không tồn tại (mỗi trang ghé tối đa 1 lần), bị huỷ giữa lúc lật trang,
//     và đường lui Prev khi pager không có nút số trang.
import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, batGoi, nap, nghi } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const shop = await nap("flow-shop.js");
const dbg = await nap("shared/dbg-input.js");
const { ctx } = b.core;

// Rút ngắn mọi nhịp chờ để test chạy trong vài trăm ms.
Object.assign(shop.NHIP_PHAN_TRANG_SHOP, {
  nghiDoLaiMs: 10,
  choDoiTrangMs: 120,
  nhipPollMs: 15,
  nghiSauLatMs: 10,
  soLanBamLai: 1,
  choDongTrangHienTaiMs: 80,
  choDongKhiCoPagerMs: 25,
});
Object.assign(shop.NHIP_TO_SANG, { choDongMs: 40, nhipMs: 10 });

/**
 * Dựng trang /portal/shop PHÂN TRANG giả khớp đúng DOM thật của Shopee (eds-react-table-pagination).
 * Mỗi phần tử có vùng toạ độ riêng để `Input.dispatchMouseEvent` (mouseReleased ở x,y) định tuyến đúng nút!
 *
 * Bố cục toạ độ (trục Y không chồng lấn):
 *   y = 100 + idx*20  : nút "Chi tiết" của dòng thứ idx trên trang hiện tại
 *   y = 500           : nút Prev (`button.eds-react-pagination-pager__button-prev`)
 *   y = 600           : nút Next (`button.eds-react-pagination-pager__button-next`)
 *   y = 700 + p*20    : ô số trang `p` (`li.eds-react-pagination-pager__page`, text = String(p))
 */
function dungPickerPhanTrang(pages, opts = {}) {
  const model = {
    pages,                                // mảng các trang, mỗi trang là mảng [{ rowKey, name, login }]
    cur: opts.startPage || 1,             // trang hiện tại (1-based)
    renderRowsOfPage: opts.startPage || 1,// trang có các dòng đang hiển thị (tách riêng `cur` để mô phỏng React đổi activePage trước khi API trả dòng!)
    coNutSo: opts.coNutSo !== false,      // false = pager chỉ có Prev/Next, không có li số trang
    coPager: opts.coPager !== false,      // false = bảng 1 trang không có pager
    loading: false,
    clickLog: [],                         // danh sách sự kiện click: "next" | "prev" | "page:N" | "detail:<rowKey>"
    truotConLai: opts.truotDau || 0,      // số cú bấm pager đầu bị trượt (không đổi gì)
    truotNextOnly: opts.truotNextOnly === true, // true = chỉ làm trượt nút mũi tên Next, còn bấm số trang vẫn ăn
    treHangMs: opts.treHangMs || 0,       // trễ đổi dòng sau khi `activePage` đã nhảy (mô phỏng API chậm)
    verifyKhiLatSang: opts.verifyKhiLatSang || null, // số trang mà khi lật sang thì tab nhảy sang /verify
    khiBamChiTiet: opts.khiBamChiTiet || null,
  };

  const makeRect = (y) => ({ left: 10, top: y - 5, width: 40, height: 10 });

  function makeRowEl(s, idx) {
    const nutChiTiet = {
      textContent: "Chi tiết",
      scrollIntoView() {},
      getBoundingClientRect: () => makeRect(100 + idx * 20),
    };
    const nameSpan = { textContent: s.name };
    const td0 = { textContent: s.name, querySelector: () => nameSpan };
    const td1Span = { textContent: s.login };
    const td1 = { textContent: s.login, querySelector: () => td1Span };
    return {
      getAttribute: (a) => (a === "data-row-key" ? s.rowKey : null),
      scrollIntoView() {},
      querySelector: (sel) => (sel.includes("shop-name-text") ? nameSpan : null),
      querySelectorAll: (sel) => {
        if (sel === "td") return [td0, td1];
        if (/button|role/.test(sel)) return [nutChiTiet];
        return [];
      },
    };
  }

  function makePagerEls() {
    if (!model.coPager) return { prev: null, next: null, pageLis: [] };
    const total = model.pages.length;
    const prevDisabled = model.cur <= 1;
    const nextDisabled = model.cur >= total;
    const prev = {
      tagName: "BUTTON",
      className: "eds-react-button eds-react-pagination-pager__button eds-react-pagination-pager__button-prev eds-react-button--icon-only" + (prevDisabled ? " disabled" : ""),
      disabled: false, // Shopee thật khoá bằng class `.disabled`, KHÔNG đặt attr disabled!
      getAttribute: () => null,
      scrollIntoView() {},
      getBoundingClientRect: () => makeRect(500),
    };
    const next = {
      tagName: "BUTTON",
      className: "eds-react-button eds-react-pagination-pager__button eds-react-pagination-pager__button-next eds-react-button--icon-only" + (nextDisabled ? " disabled" : ""),
      disabled: false,
      getAttribute: () => null,
      scrollIntoView() {},
      getBoundingClientRect: () => makeRect(600),
    };
    const pageLis = model.coNutSo
      ? model.pages.map((_, i) => {
          const p = i + 1;
          return {
            tagName: "LI",
            textContent: String(p),
            className: "eds-react-pagination-pager__page" + (p === model.cur ? " active" : ""),
            disabled: false,
            getAttribute: () => null,
            closest: () => null,
            scrollIntoView() {},
            getBoundingClientRect: () => makeRect(700 + p * 20),
          };
        })
      : [];
    return { prev, next, pageLis };
  }

  function chuyenTrang(moi, via) {
    if (moi < 1 || moi > model.pages.length || moi === model.cur) return;
    if (model.truotConLai > 0 && (!model.truotNextOnly || via === "next")) { model.truotConLai--; return; }
    if (model.verifyKhiLatSang === moi) {
      st.tabs[1].url = "https://banhang.shopee.vn/verify/traffic";
      return;
    }
    model.cur = moi;
    if (model.treHangMs > 0) {
      // React đổi activePage NGAY, còn hàng cũ vẫn nằm đó trong `treHangMs` rồi mới đổi sang hàng mới!
      setTimeout(() => { model.renderRowsOfPage = moi; }, model.treHangMs);
    } else {
      model.renderRowsOfPage = moi;
    }
  }

  const origExec = chrome.scripting.executeScript;
  chrome.scripting.executeScript = async ({ target, func, args }) => {
    const tab = st.tabs[target.tabId];
    if (!tab) throw new Error("No tab with id: " + target.tabId);
    const u = new URL(tab.url);
    globalThis.location = { hostname: u.hostname, origin: u.origin, href: tab.url, pathname: u.pathname };
    const rows = (model.pages[model.renderRowsOfPage - 1] || []).map((s, idx) => makeRowEl(s, idx));
    const { prev, next, pageLis } = makePagerEls();
    const loadingEl = model.loading ? [{ getBoundingClientRect: () => ({ left: 0, top: 0, width: 50, height: 50 }) }] : [];
    const pagerWrap = model.coPager
      ? [{ outerHTML: '<div class="eds-react-pagination eds-react-table-pagination">pager</div>', getBoundingClientRect: () => ({ left: 0, top: 500, width: 300, height: 32 }) }]
      : [];

    globalThis.document = {
      cookie: "",
      querySelectorAll(sel) {
        if (sel.includes("tr[data-row-key]")) return rows;
        if (sel.includes("button-next") || sel.includes("next")) return next ? [next] : [];
        if (sel.includes("button-prev") || sel.includes("prev")) return prev ? [prev] : [];
        if (sel.includes("pager__page")) return pageLis;
        if (sel.includes("loading") || sel.includes("spinning")) return loadingEl;
        if (sel.includes("eds-react-table-pagination") || sel.includes("pagination")) return pagerWrap;
        return [];
      },
      querySelector(sel) {
        if (sel.startsWith("tr[data-row-key='")) {
          const key = sel.slice("tr[data-row-key='".length, sel.indexOf("']"));
          return rows.find((r) => r.getAttribute("data-row-key") === key) || null;
        }
        if (sel.includes("pager__page.active") || sel.includes("active") || sel.includes("aria-current")) {
          return pageLis.find((li) => li.className.includes("active")) || null;
        }
        return null;
      },
    };
    return [{ result: await func(...(args || [])) }];
  };

  const origSend = chrome.debugger.sendCommand;
  chrome.debugger.sendCommand = (target, method, params, cb) => {
    if (method === "Input.dispatchMouseEvent" && params.type === "mouseReleased") {
      const y = params.y;
      if (Math.abs(y - 500) <= 5) {
        model.clickLog.push("prev");
        chuyenTrang(model.cur - 1, "prev");
      } else if (Math.abs(y - 600) <= 5) {
        model.clickLog.push("next");
        chuyenTrang(model.cur + 1, "next");
      } else if (y >= 710) {
        const p = Math.round((y - 700) / 20);
        model.clickLog.push("page:" + p);
        chuyenTrang(p, "page");
      } else if (y >= 95 && y < 400) {
        const idx = Math.round((y - 100) / 20);
        const row = (model.pages[model.renderRowsOfPage - 1] || [])[idx];
        model.clickLog.push("detail:" + (row ? row.rowKey : "?"));
        if (model.khiBamChiTiet) model.khiBamChiTiet(row);
      }
    }
    cb && cb();
  };

  return {
    model,
    tra() {
      chrome.scripting.executeScript = origExec;
      chrome.debugger.sendCommand = origSend;
    },
  };
}

const BA_TRANG = [
  [{ rowKey: "101", name: "Shop A1", login: "a1" }, { rowKey: "102", name: "Shop A2", login: "a2" }],
  [{ rowKey: "201", name: "Shop B1", login: "b1" }, { rowKey: "202", name: "Shop B2", login: "b2" }],
  [{ rowKey: "301", name: "Shop C1", login: "c1" }],
];

async function datLai() {
  st.datLai();
  ctx.listTabId = null; ctx.shopTabId = null; ctx.shopPageMap = {};
  await dbg.ensureDbg(null);
  st.datLai();
  b.lay();
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  ctx.listTabId = 1;
}

// ───────────────────────── doReadShopList phân trang ─────────────────────────

test("T1 — doReadShopList: quét đủ 3 trang theo đúng thứ tự, bỏ trùng, lưu shopPageMap, rồi về lại trang 1", async () => {
  await datLai();
  // Trang 2 cố tình chứa trùng 102 để kiểm chứng khử trùng.
  const pages = [
    [{ rowKey: "101", name: "Shop A1", login: "a1" }, { rowKey: "102", name: "Shop A2", login: "a2" }],
    [{ rowKey: "102", name: "Shop A2", login: "a2" }, { rowKey: "201", name: "Shop B1", login: "b1" }],
    [{ rowKey: "301", name: "Shop C1", login: "c1" }],
  ];
  const p = dungPickerPhanTrang(pages);
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const goi = b.lay();
  const pd = goi.find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.ok(pd, "phải gửi pageData shopList");
  assert.equal(pd.complete, true, "quét đủ mọi trang phải báo complete: true");
  const list = JSON.parse(pd.data);
  assert.deepEqual(list.map((s) => s.rowKey), ["101", "102", "201", "301"]);
  assert.deepEqual(ctx.shopPageMap, { "101": 1, "102": 1, "201": 2, "301": 3 });
  assert.equal(p.model.cur, 1, "quét xong phải đưa picker về lại trang 1");
  assert.ok(goi.some((m) => m.action === "progress" && m.message.includes("4 shop qua 3 trang")));
});

test("T2 — doReadShopList khi picker đang đứng sẵn ở trang 2: về trang 1 TRƯỚC rồi mới quét đủ 3 trang", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { startPage: 2 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102", "201", "202", "301"]);
  assert.equal(p.model.cur, 1);
});

test("T3 — doReadShopList bảng 1 trang (Next đã disabled): KHÔNG bấm chuột, KHÔNG attach debugger", async () => {
  await datLai();
  const p = dungPickerPhanTrang([BA_TRANG[0]]);
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.equal(pd.complete, true);
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102"]);
  assert.deepEqual(p.model.clickLog, []);
  assert.deepEqual(st.daAttach, []);
});

test("T4 — doReadShopList trên React API chậm (activePage nhảy sang '2' ngay nhưng hàng mới tới sau choDoiTrangMs): KHÔNG bấm đè Next (không bỏ sót trang 2)", async () => {
  await datLai();
  // choDoiTrangMs = 120ms, đặt trễ hàng 160ms (> 1 nhịp chờ nhưng < 2 nhịp chờ): nhịp 1 thấy `pagerJumped` → CHỈ chờ thêm, KHÔNG bấm lần 2!
  const p = dungPickerPhanTrang(BA_TRANG, { treHangMs: 160 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102", "201", "202", "301"]);
  const nextClicks = p.model.clickLog.filter((c) => c === "next").length;
  assert.equal(nextClicks, 2, "3 trang chỉ được bấm Next đúng 2 lần — bấm thêm là nhảy cóc mất trang 2: " + p.model.clickLog.join(","));
});

test("T5 — doReadShopList: cú bấm Next đầu trượt thật (cả hàng lẫn activePage không đổi) → bấm lại 1 lần và đọc đủ 3 trang", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { truotDau: 1 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102", "201", "202", "301"]);
  assert.equal(p.model.clickLog.filter((c) => c === "next").length, 3, "1 cú trượt + 2 cú ăn");
});

test("T6 — doReadShopList gặp /verify khi lật sang trang 2 → gửi captcha, KHÔNG gửi shopList thiếu", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { verifyKhiLatSang: 2 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const goi = b.lay();
  assert.deepEqual(goi.map((m) => m.action), ["captcha"]);
});

// ───────────────────────── openShopDetail phân trang ─────────────────────────

test("T7 — openShopDetail tuần tự qua 3 trang: cùng trang 0 nhịp lật, sang trang mới đúng 1 cú bấm", async () => {
  await datLai();
  let nextTabId = 10;
  const p = dungPickerPhanTrang(BA_TRANG, {
    khiBamChiTiet: () => { st.them(nextTabId++, "https://banhang.shopee.vn/"); },
  });
  try {
    await shop.doReadShopList();
    b.lay();
    p.model.clickLog.length = 0;

    // Trang 1: 101, 102 → 0 cú lật
    await shop.openShopDetail("101");
    await shop.doCloseShopTab(false);
    await shop.openShopDetail("102");
    await shop.doCloseShopTab(false);
    assert.deepEqual(p.model.clickLog, ["detail:101", "detail:102"]);

    // Trang 2: 201 nhảy 1 lần sang trang 2; 202 đang sẵn trang 2 → 0 cú lật!
    await shop.openShopDetail("201");
    await shop.doCloseShopTab(false);
    await shop.openShopDetail("202");
    await shop.doCloseShopTab(false);
    assert.deepEqual(p.model.clickLog, ["detail:101", "detail:102", "page:2", "detail:201", "detail:202"]);

    // Trang 3: 301 nhảy 1 lần sang trang 3!
    await shop.openShopDetail("301");
    await shop.doCloseShopTab(false);
    assert.deepEqual(p.model.clickLog, ["detail:101", "detail:102", "page:2", "detail:201", "detail:202", "page:3", "detail:301"]);
  } finally { p.tra(); }

  const opened = b.lay().filter((m) => m.action === "shopOpened").length;
  assert.equal(opened, 5, "mở đủ 5 shop qua 3 trang");
});

test("T8 — openShopDetail nhảy ngược từ trang 3 về trang 1 khi MẤT shopPageMap (SW restart): vòng về trang 1 và mở được", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, {
    startPage: 3,
    khiBamChiTiet: () => { st.them(20, "https://banhang.shopee.vn/"); },
  });
  try {
    // ctx.shopPageMap rỗng (giả lập SW vừa dựng lại và mất map)
    await shop.openShopDetail("102");
  } finally { p.tra(); }

  assert.deepEqual(b.actions(), ["shopOpened"]);
  assert.equal(p.model.cur, 1);
  assert.equal(ctx.shopPageMap["102"], 1, "tìm thấy phải cập nhật lại shopPageMap");
});

test("T9 — openShopDetail khi gợi ý shopPageMap LỆCH (nhảy từ trang 1 sang trang 3, bỏ qua trang 2 nơi shop vừa dời tới): vẫn vòng tìm thấy trang 2", async () => {
  await datLai();
  ctx.shopPageMap = { "202": 3 }; // gợi ý sai (shop thực tế ở trang 2)
  const p = dungPickerPhanTrang(BA_TRANG, {
    startPage: 1,
    khiBamChiTiet: () => { st.them(21, "https://banhang.shopee.vn/"); },
  });
  try {
    await shop.openShopDetail("202");
  } finally { p.tra(); }

  assert.deepEqual(b.actions(), ["shopOpened"]);
  assert.equal(p.model.cur, 2);
  assert.equal(ctx.shopPageMap["202"], 2);
});

test("T10 — openShopDetail shop KHÔNG tồn tại trên cả 3 trang: ghé mỗi trang đúng 1 lần, báo lỗi nêu rõ số trang", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { startPage: 2 });
  try {
    await shop.openShopDetail("999");
  } finally { p.tra(); }

  const goi = b.lay();
  assert.equal(goi.length, 1);
  assert.equal(goi[0].action, "error");
  assert.match(goi[0].message, /không thấy nút Chi tiết của shop 999.*3 trang/);
});

test("T11 — openShopDetail bị huỷ bởi detachDebugger giữa lúc lật trang: dừng ngay, KHÔNG bấm Chi tiết, KHÔNG gửi error/shopOpened", async () => {
  await datLai();
  let daHuy = false;
  const p = dungPickerPhanTrang(BA_TRANG, {
    startPage: 1,
    treHangMs: 60,
    khiBamChiTiet: () => { st.them(22, "https://banhang.shopee.vn/"); },
  });
  try {
    const prom = shop.openShopDetail("301");
    await nghi(35);
    daHuy = true;
    await shop.doDetachDebugger();
    await prom;
  } finally { p.tra(); }

  assert.ok(daHuy);
  assert.ok(!p.model.clickLog.some((c) => c.startsWith("detail:")), "không được bấm Chi tiết sau khi đã huỷ: " + p.model.clickLog.join(","));
  assert.deepEqual(b.lay(), [], "lệnh bị huỷ phải im lặng");
});

test("T12 — openShopDetail gặp /verify khi lật trang → gửi captcha", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { startPage: 1, verifyKhiLatSang: 2 });
  try {
    await shop.openShopDetail("201");
  } finally { p.tra(); }

  assert.deepEqual(b.actions(), ["captcha"]);
});

test("T13 — pager chỉ có Prev/Next (không có nút số trang): vẫn quét đủ 3 trang và về lại trang 1 bằng Prev", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { coNutSo: false });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.equal(pd.complete, true);
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102", "201", "202", "301"]);
  assert.equal(p.model.cur, 1, "không có nút số '1' vẫn phải về được trang 1 bằng Prev");
  assert.ok(p.model.clickLog.includes("prev"), "phải dùng nút Prev làm đường lui");
});

test("T14 — doReadShopList lật sang trang 2 trượt hẳn → vẫn gửi shop trang 1 nhưng complete: false (để C# KHÔNG xoá shop trang sau)", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { truotDau: 99 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.ok(pd, "phải gửi pageData shopList");
  assert.equal(pd.complete, false, "lật trang trượt phải báo complete: false");
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102"]);
});

test("T15 — doReadShopList picker đang ở trang 2 nhưng không về được trang 1 → complete: false (thiếu trang 1)", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { startPage: 2, truotDau: 99 });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.ok(pd, "phải gửi pageData shopList");
  assert.equal(pd.complete, false, "không về được trang 1 phải báo complete: false");
});

test("T16 — doReadShopList gặp trang lặp dấu (rowSig trùng) → complete: false", async () => {
  await datLai();
  const pagesTrung = [
    [{ rowKey: "101", name: "Shop A1", login: "a1" }],
    [{ rowKey: "201", name: "Shop B1", login: "b1" }],
    [{ rowKey: "101", name: "Shop A1", login: "a1" }], // trùng dấu trang 1
  ];
  const p = dungPickerPhanTrang(pagesTrung);
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.ok(pd);
  assert.equal(pd.complete, false, "trùng dấu trang phải báo complete: false");
});

test("T17 — doReadShopList: nút Next trượt hẳn nhưng ô số trang vẫn bấm được → tự rơi sang bấm số trang 2, 3 và trả complete: true", async () => {
  await datLai();
  const p = dungPickerPhanTrang(BA_TRANG, { truotDau: 99, truotNextOnly: true });
  try {
    await shop.doReadShopList();
  } finally { p.tra(); }

  const pd = b.lay().find((m) => m.action === "pageData" && m.kind === "shopList");
  assert.ok(pd, "phải gửi pageData shopList");
  assert.equal(pd.complete, true, "rơi sang bấm ô số trang thành công phải báo complete: true");
  assert.deepEqual(JSON.parse(pd.data).map((s) => s.rowKey), ["101", "102", "201", "202", "301"]);
  assert.ok(p.model.clickLog.includes("page:2"));
  assert.ok(p.model.clickLog.includes("page:3"));
  assert.equal(p.model.cur, 1);
});

test("T18 — doReadShopList: tab chuyển sang /verify ngay sau khi Next trượt → phát captcha, KHÔNG fallback bấm ô số trang hay gửi shopList thiếu", async () => {
  await datLai();
  const cuCho = shop.NHIP_PHAN_TRANG_SHOP.choDoiTrangMs;
  const cuLai = shop.NHIP_PHAN_TRANG_SHOP.soLanBamLai;
  shop.NHIP_PHAN_TRANG_SHOP.choDoiTrangMs = 0;
  shop.NHIP_PHAN_TRANG_SHOP.soLanBamLai = 0;
  const p = dungPickerPhanTrang(BA_TRANG, { truotDau: 99, truotNextOnly: true });
  const origExec = chrome.scripting.executeScript;
  let daBatVerify = false;
  chrome.scripting.executeScript = async (arg) => {
    const res = await origExec(arg);
    if (!daBatVerify && arg.func?.name === "pageShopPickerState" && p.model.clickLog.includes("next")) {
      daBatVerify = true;
      st.tabs[1].url = "https://banhang.shopee.vn/verify/traffic";
    }
    return res;
  };
  try {
    await shop.doReadShopList();
  } finally {
    chrome.scripting.executeScript = origExec;
    p.tra();
    shop.NHIP_PHAN_TRANG_SHOP.choDoiTrangMs = cuCho;
    shop.NHIP_PHAN_TRANG_SHOP.soLanBamLai = cuLai;
  }

  assert.ok(daBatVerify, "phải giả lập tab sang /verify ngay sau khi Next trượt");
  assert.deepEqual(b.actions(), ["captcha"]);
  assert.ok(!p.model.clickLog.some((c) => c.startsWith("page:")), "không được bấm ô số trang sau khi gặp /verify");
});
