// Môi trường GIẢ cho test extension Đơn hàng: `chrome.*` + một "trang" tối thiểu (location / document / fetch) để chạy
// được các hàm trong flow-shop.js / page-funcs.js dưới Node, không cần trình duyệt.
//
// Cách dùng: gọi `dungMoiTruong()` TRƯỚC khi `import` bất kỳ module nào của extension (chúng đụng `chrome` lúc nạp / lúc chạy),
// rồi `await nap("flow-shop.js")`. Mỗi file test chạy trong tiến trình Node riêng (`node --test`) nên trạng thái module
// (ctx, thế hệ chờ đăng nhập…) không rò giữa các file; trong cùng file thì gọi `st.datLai()` đầu mỗi test.
import path from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";

export const GOC = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");

export const nap = (tep) => import(pathToFileURL(path.join(GOC, tep)).href);

/** shop_info trả theo chế độ của TAB đang chạy page-func: "ok" | "chua-dang-nhap" (code != 0) | "http401" | "mang-chet". */
export function dungMoiTruong() {
  const st = {
    tabs: {},                 // id -> { id, url, status }
    cds: "CDS-COOKIE",        // cookie SPC_CDS mà chrome.cookies trả (rỗng = không có)
    cheDoMacDinh: "chua-dang-nhap",
    cheDoTheoTab: {},         // id -> chế độ riêng của tab
    shopId: 1843718137,
    tenShop: "  Shop   Của  Tôi ",
    soDongPicker: 0,          // số dòng tr[data-row-key] mà trang giả có (kiểm nhánh KHÔNG direct)
    cacRowKey: null,          // null = dòng tr[data-row-key='<bất kỳ>'] đều "có" (như cũ); mảng chuỗi = CHỈ các key này có dòng (test tô sáng "không thấy dòng")
    theStyle: {},             // id -> thẻ <style> mà page-func đã gắn vào trang (test tô sáng)
    daCuonToiDong: 0,         // số lần dòng trang giả bị scrollIntoView (test tô sáng)
    fetchLog: [],
    daAttach: [],             // tabId đã chrome.debugger.attach (attach vào tabId null — "nhả" của ensureDbg(null) — không tính)
    daNha: [],                // tabId đã chrome.debugger.detach
    daDong: [],               // tabId đã chrome.tabs.remove
    daTao: [],                // props đã chrome.tabs.create
    khiNhanChuot: null,       // (type) => void — hook cho sendCommand Input.dispatchMouseEvent
    khiAttach: null,          // (tabId) => void — hook khi chrome.debugger.attach (mô phỏng trang đổi URL ngay lúc attach)
    tabHienTai: null,
    datLai() {
      for (const k of Object.keys(st.tabs)) delete st.tabs[k];
      st.cds = "CDS-COOKIE"; st.cheDoMacDinh = "chua-dang-nhap"; st.cheDoTheoTab = {};
      st.shopId = 1843718137; st.soDongPicker = 0; st.khiNhanChuot = null; st.khiAttach = null;
      st.fetchLog.length = 0; st.daAttach.length = 0; st.daNha.length = 0; st.daDong.length = 0; st.daTao.length = 0;
      st.cacRowKey = null; st.theStyle = {}; st.daCuonToiDong = 0;
    },
    them(id, url, extra = null) { st.tabs[id] = { id, url, status: "complete", ...(extra || {}) }; return st.tabs[id]; },
  };

  const cheDo = () => st.cheDoTheoTab[st.tabHienTai] ?? st.cheDoMacDinh;

  function datTrang(tab) {
    const u = new URL(tab.url);
    st.tabHienTai = tab.id;
    globalThis.location = { hostname: u.hostname, origin: u.origin, href: tab.url, pathname: u.pathname };
    const nutChiTiet = {
      textContent: "Chi tiết",
      scrollIntoView() {},
      getBoundingClientRect: () => ({ left: 10, top: 10, width: 20, height: 10 }),
    };
    const hang = {
      getAttribute: () => "777",
      scrollIntoView() { st.daCuonToiDong++; },
      querySelector: () => null,
      querySelectorAll: (sel) => (/button|role/.test(sel) ? [nutChiTiet] : []),
    };
    globalThis.document = {
      cookie: "a=1; SPC_CDS=FROMDOC; b=2",
      querySelectorAll: (sel) => (sel.includes("tr[data-row-key]") ? Array.from({ length: st.soDongPicker }, () => hang) : []),
      querySelector: (sel) => {
        if (!sel.startsWith("tr[data-row-key='") || !(st.soDongPicker > 0)) return null;
        const key = sel.slice("tr[data-row-key='".length, sel.indexOf("']"));
        return st.cacRowKey === null || st.cacRowKey.includes(key) ? hang : null;
      },
      getElementById: (id) => st.theStyle[id] ?? null,
      createElement: () => ({ id: "", textContent: "" }),
      head: { appendChild: (el) => { st.theStyle[el.id] = el; } },
    };
    globalThis.fetch = async (url, init) => {
      st.fetchLog.push({ url, init });
      const c = cheDo();
      if (c === "mang-chet") throw new Error("mạng chết");
      if (c === "http401") return { ok: false, status: 401, json: async () => ({}) };
      if (c === "chua-dang-nhap") return { ok: true, status: 200, json: async () => ({ code: 190000001, message: "not login" }) };
      return { ok: true, status: 200, json: async () => ({ code: 0, data: { shop_id: st.shopId, name: st.tenShop } }) };
    };
  }

  globalThis.window = globalThis;
  globalThis.chrome = {
    runtime: { onMessage: { addListener() {} }, onConnect: { addListener() {} }, lastError: null },
    storage: { session: { set() {}, get(k, cb) { cb({}); } } },
    alarms: { create() {}, onAlarm: { addListener() {} } },
    cookies: { get: async () => (st.cds ? { value: st.cds } : null) },
    debugger: {
      attach(t, v, cb) {
        if (t.tabId == null) { chrome.runtime.lastError = { message: "Invalid target" }; cb(); chrome.runtime.lastError = null; return; }
        st.daAttach.push(t.tabId); if (st.khiAttach) st.khiAttach(t.tabId); cb();
      },
      detach(t, cb) { st.daNha.push(t.tabId); cb && cb(); },
      sendCommand(t, method, params, cb) { if (method === "Input.dispatchMouseEvent" && st.khiNhanChuot) st.khiNhanChuot(params.type); cb && cb(); },
      onDetach: { addListener() {} },
    },
    tabs: {
      async get(id) { if (!st.tabs[id]) throw new Error("No tab with id " + id); return st.tabs[id]; },
      async query(q = {}) {
        let all = Object.values(st.tabs);
        if (q.url) { const pre = q.url.replace(/\*$/, ""); all = all.filter((t) => t.url.startsWith(pre)); }
        return all;
      },
      async create(props = {}) {
        const ids = Object.keys(st.tabs).map(Number).filter(Number.isFinite);
        const id = (ids.length ? Math.max(...ids) : 100) + 1;
        const tab = {
          id,
          url: props.url || "",
          status: "complete",
          active: props.active !== false,
          ...(props.windowId != null ? { windowId: props.windowId } : {}),
        };
        st.tabs[id] = tab;
        st.daTao.push({ ...props, id });
        return tab;
      },
      async update(id, { url }) { st.tabs[id].url = url; st.tabs[id].status = "complete"; return st.tabs[id]; },
      async remove(id) { st.daDong.push(id); delete st.tabs[id]; },
      async reload() {},
      onUpdated: { addListener() {}, removeListener() {} },
      onRemoved: { addListener() {}, removeListener() {} },
    },
    scripting: {
      async executeScript({ target, func, args }) {
        const tab = st.tabs[target.tabId];
        if (!tab) throw new Error("No tab with id: " + target.tabId);
        datTrang(tab);
        return [{ result: await func(...(args || [])) }];
      },
    },
  };
  return st;
}

/** Bắt mọi gói extension gửi lên C# (core.send → bridge.send). */
export async function batGoi() {
  const core = await nap("core.js");
  const goi = [];
  core.bridge.send = (o) => { goi.push(o); return true; };
  return {
    core,
    goi,
    lay: () => goi.splice(0, goi.length),
    actions: () => goi.map((m) => m.action),
  };
}

export const nghi = (ms) => new Promise((r) => setTimeout(r, ms));
