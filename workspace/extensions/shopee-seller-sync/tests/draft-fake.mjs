// DOM giả của trang Bản nháp (Seller Centre) + đồng hồ giả, dùng chung cho publish.test.mjs (không có đuôi *.test.mjs nên node --test không chạy nó như một test).
// Mô phỏng đủ những gì giao diện thật cho thấy: nhãn "Chọn tất cả" ở đầu bảng, dòng có ô tick (name = id) + nút "Hiển thị" riêng (mờ + lý do trong popover), thanh dưới hiện khi có dòng được tick
// (Xóa / Ẩn / Hiển thị primary; Hiển thị mờ khi quá số tối đa hoặc có SP chưa đủ điều kiện), hộp thoại xác nhận / báo kết quả, phân trang, vòng quay "đang tải", trang tải lại hẳn.

/** Đồng hồ giả: sleep(ms) cộng thời gian, chạy các hẹn giờ đến hạn, rồi nhường microtask. */
export const makeClock = (start = 1_800_000_000_000) => {
  let now = start;
  const timers = [];
  const sleeps = [];
  const clock = {
    now: () => now,
    sleeps,
    at(ms, fn) { timers.push({ t: now + ms, fn }); },
    advance(ms) {
      now += ms;
      for (;;) {
        timers.sort((a, b) => a.t - b.t);
        if (timers.length === 0 || timers[0].t > now) break;
        timers.shift().fn();
      }
    },
    sleep: async (ms) => { sleeps.push(ms); clock.advance(ms); await Promise.resolve(); },
  };
  return clock;
};

/** Ném khi "trang tải lại hẳn" (mã content script cũ chết). */
export class Reloaded extends Error {}

export const makeDraftPage = ({
  core, clock, ids, pageSize = 20, maxSelect = Infinity, publishable = () => true, mode = "refresh", modal = null, refreshMs = 2_000, stuck = new Set(), rowReason = "Sản phẩm chưa đủ điều kiện hiển thị",
  hiddenModals = false, quota = Infinity, tipN = null, footerLagMs = 0, extraBodyText = "", maxReason = "Bạn đã chọn quá số sản phẩm tối đa được hiển thị", infoText = "Đã gửi yêu cầu hiển thị sản phẩm", confirmText = "Bạn có chắc muốn hiển thị các sản phẩm đã chọn?",
}) => {
  const D = core.DRAFT_UI;
  // footerLagMs: nút thanh dưới phản ánh số dòng tick của footerLagMs trước (Vue cập nhật chậm) — để thử đọc trạng thái cũ
  const sizeLog = [{ t: -Infinity, n: 0 }];
  const checkedSet = new Set();
  for (const m of ["add", "delete", "clear"]) { const f = checkedSet[m].bind(checkedSet); checkedSet[m] = (...a) => { const r = f(...a); sizeLog.push({ t: clock.now(), n: checkedSet.size }); return r; }; }
  const seenSize = () => { if (footerLagMs <= 0) return checkedSet.size; const cut = clock.now() - footerLagMs; let n = 0; for (const e of sizeLog) if (e.t <= cut) n = e.n; return n; };
  const page = {
    all: [...ids], pageIdx: 0, checked: checkedSet, loading: false, reloadRequested: false, publishClicks: [], clickTimes: [], quota, dangerClicks: [], hiddenClicks: [], modalClicks: [], currentModal: null, headerClicks: 0, rowClicks: 0, nextClicks: 0,
  };
  const pageIds = () => page.all.slice(page.pageIdx * pageSize, (page.pageIdx + 1) * pageSize);

  const mkEl = (o = {}) => {
    const e = {
      tagName: o.tag ?? "DIV", className: o.cls ?? "", hidden: false, name: o.name, q: o.q ?? {}, attrs: o.attrs ?? {}, parentElement: null,
      get textContent() { return typeof o.text === "function" ? o.text() : (o.text ?? ""); },
      get disabled() { return typeof o.disabled === "function" ? o.disabled() : Boolean(o.disabled); },
      get checked() { return typeof o.checked === "function" ? o.checked() : Boolean(o.checked); },
      // hình học + style tính toán: mặc định có diện tích (100x30); phần tử gắn sẵn-nhưng-ẩn của Seller Centre có cao 0 (o.rect) / mask display:none (o.style)
      rect: o.rect ?? { width: 100, height: 30 }, style: o.style ?? {},
      getBoundingClientRect() { return e.rect; },
      click() { o.onClick?.(e); },
      getAttribute(n) { return n in e.attrs ? e.attrs[n] : (n === "disabled" && e.disabled ? "" : null); },
      querySelector(s) { return (e.q[s] ?? [])[0] ?? null; },
      querySelectorAll(s) { return e.q[s] ?? []; },
      closest(s) { return o.closest?.[s] ?? null; },
    };
    return e;
  };

  // ── phần tử cố định ──
  const loadingEl = mkEl({ cls: "eds-table__loading" });
  const emptyEl = mkEl({ cls: "eds-table__empty", text: "Không có dữ liệu" });
  const toggleAllOnPage = () => {
    const ps = pageIds();
    page.headerClicks++;
    if (ps.length > 0 && ps.every((id) => page.checked.has(id))) for (const id of ps) page.checked.delete(id);
    else for (const id of ps) page.checked.add(id);
  };
  const headerLabel = mkEl({ tag: "LABEL", cls: "eds-checkbox product-checkbox", onClick: toggleAllOnPage });
  const footerEl = mkEl({ cls: "fix-footer" });
  const countEl = mkEl({ cls: "count", text: () => String(page.checked.size) });
  const footerReason = () => (page.checked.size > Math.min(maxSelect, page.quota) ? (tipN === null ? maxReason : `Chỉ có thể hiển thị tối đa ${tipN} sản phẩm đang ẩn, bạn vui lòng chọn lại.`) : [...page.checked].some((id) => !publishable(id)) ? rowReason : "");
  const okFor = (n) => n > 0 && n <= Math.min(maxSelect, page.quota) && [...page.checked].every((id) => publishable(id));
  const footerOk = () => okFor(seenSize());          // cái nút HIỂN THỊ (có thể cũ)
  const footerReallyOk = () => okFor(page.checked.size);
  const footerPopover = mkEl({ cls: "eds-popover", q: { [D.popoverContent]: [mkEl({ cls: "eds-popover__content", text: footerReason })] } });
  const danger = (label) => mkEl({ tag: "BUTTON", cls: "eds-button eds-button--normal", text: label, onClick: () => { page.dangerClicks.push(label); } });
  const perform = (ids) => {
    const removed = ids.filter((id) => !stuck.has(id));
    const apply = () => {
      page.all = page.all.filter((id) => !removed.includes(id));
      page.quota -= removed.length;                       // quota: số SP còn được hiển thị thêm (hết → nút riêng của dòng mờ)
      page.checked.clear();
      page.pageIdx = 0;
    };
    if (mode === "reload") { apply(); page.reloadRequested = true; return; }
    if (mode === "none") return;
    clock.at(200, () => { page.loading = true; });
    clock.at(refreshMs, () => { apply(); page.loading = false; });
  };
  const publishBtn = mkEl({
    tag: "BUTTON", cls: () => `eds-button eds-button--primary${footerOk() ? "" : " disabled"}`, text: "Hiển thị", disabled: () => !footerOk(), closest: { [D.popover]: footerPopover },
    onClick: () => {
      if (!footerReallyOk()) return;
      const ids = [...page.checked];
      page.publishClicks.push(ids);
      page.clickTimes.push(clock.now());
      if (modal === "confirm") page.currentModal = { text: confirmText, buttons: [["Hủy", false, () => { page.currentModal = null; }], ["Xác nhận", true, () => { page.currentModal = null; perform(ids); }]] };
      else if (modal === "info") { perform(ids); page.currentModal = { text: infoText, buttons: [["OK", true, () => { page.currentModal = null; }]] }; }
      else if (modal === "danger") page.currentModal = { text: "Sản phẩm lỗi sẽ bị xóa khỏi bản nháp", buttons: [["Xác nhận", true, () => { page.currentModal = null; perform(ids); }]] };
      else perform(ids);
    },
  });
  // className động: cho adapter đọc `className` như chuỗi
  Object.defineProperty(publishBtn, "className", { get: () => `eds-button eds-button--primary${footerOk() ? "" : " disabled"}` });
  const footerButtons = [danger("Xóa"), danger("Ẩn"), publishBtn];
  const nextEl = mkEl({
    cls: "eds-pager__button-next", disabled: () => (page.pageIdx + 1) * pageSize >= page.all.length,
    onClick: () => {
      if ((page.pageIdx + 1) * pageSize >= page.all.length) return;
      page.nextClicks++;
      page.pageIdx++;
      page.loading = true;
      clock.at(300, () => { page.loading = false; });
    },
  });
  Object.defineProperty(nextEl, "className", { get: () => `eds-pager__button-next${(page.pageIdx + 1) * pageSize >= page.all.length ? " disabled" : ""}` });

  const rowEls = () => pageIds().map((id) => {
    const input = mkEl({ tag: "INPUT", cls: "eds-checkbox__input", name: String(id), checked: () => page.checked.has(id) });
    const label = mkEl({ tag: "LABEL", cls: "eds-checkbox product-checkbox", onClick: () => { page.rowClicks++; if (page.checked.has(id)) page.checked.delete(id); else page.checked.add(id); } });
    input.closest = (s) => (s === "label" ? label : null);
    const ok = publishable(id) && page.quota > 0;
    const pop = mkEl({ cls: "eds-popover", q: { [D.popoverContent]: [mkEl({ cls: "eds-popover__content", text: ok ? "" : rowReason })] } });
    const act = mkEl({ tag: "BUTTON", cls: `eds-button${ok ? "" : " disabled"}`, text: "Hiển thị", disabled: !ok, closest: { [D.popover]: pop }, onClick: () => { if (ok) page.publishClicks.push([id]); } });
    Object.defineProperty(act, "className", { value: `eds-button${ok ? "" : " disabled"}` });
    return mkEl({
      cls: "draft-product-list-table-row",
      q: {
        [D.rowBox]: [input], [D.rowLink]: [mkEl({ tag: "A", attrs: { href: `/portal/product/unpublished/${id}` } })], [D.rowAction]: [act],
        ".product-sku": [mkEl({ text: `SKU sản phẩm: B${id}` })],
      },
    });
  });

  // Ba hộp thoại Shopee luôn gắn sẵn nhưng ẩn (rộng 1263, CAO 0, .eds-modal__mask display:none): feedback, "Gửi thành công! Đóng", diagnosis-result-modal.
  const OPEN_PARTS = ".eds-modal__box, .eds-modal__container, .eds-modal__content, button";
  const hiddenModalEls = () => {
    const flat = { width: 1263, height: 0 };
    const mk = (cls, text, btnLabels) => {
      const btns = btnLabels.map((label) => mkEl({ tag: "BUTTON", cls: "eds-button eds-button--primary", text: label, rect: flat, onClick: () => { page.hiddenClicks.push(label); } }));
      const mask = mkEl({ cls: "eds-modal__mask", style: { display: "none" }, rect: flat });
      return mkEl({ cls, text, rect: flat, q: { [D.modalButton]: btns, [D.modalClose]: [], [OPEN_PARTS]: btns, ".eds-modal__mask": [mask] } });
    };
    return [mk("eds-modal", "Thông tin góp ý Báo cáo một lỗi", []), mk("eds-modal", "Gửi thành công!Đóng", ["Đóng"]), mk("eds-modal diagnosis-result-modal", "Quy trình đã được quay lại", [])];
  };
  const modalEls = () => {
    const m = page.currentModal;
    if (!m) return hiddenModals ? hiddenModalEls() : [];
    const btns = m.buttons.map(([label, primary, fn]) => mkEl({
      tag: "BUTTON", cls: `eds-button ${primary ? "eds-button--primary" : "eds-button--normal"}`, text: label, onClick: () => { page.modalClicks.push(label); fn(); },
    }));
    const box = mkEl({ cls: "eds-modal__box" });
    const open = mkEl({ cls: "eds-modal", text: () => `${m.text} ${m.buttons.map((b) => b[0]).join(" ")}`, q: { [D.modalButton]: btns, [D.modalClose]: [], [OPEN_PARTS]: [box, ...btns] } });
    return hiddenModals ? [...hiddenModalEls(), open] : [open];
  };

  const qsa = (sel) => {
    switch (sel) {
      case D.loading: return page.loading ? [loadingEl] : [];
      case D.empty: return !page.loading && pageIds().length === 0 ? [emptyEl] : [];
      case D.row: return rowEls();
      case D.header: return pageIds().length > 0 ? [headerLabel] : [];
      case D.footer: return page.checked.size > 0 ? [footerEl] : [];
      case D.selectedCount: return page.checked.size > 0 ? [countEl] : [];
      case D.footerButtons: return page.checked.size > 0 ? footerButtons : [];
      case D.modal: return modalEls();
      case D.pagerNext: return [nextEl];
      default: return [];
    }
  };
  page.document = {
    querySelectorAll: qsa,
    querySelector: (s) => qsa(s)[0] ?? null,
    defaultView: { getComputedStyle: (el) => el.style ?? {} },
    body: { get textContent() { return `${extraBodyText}Bản nháp ${page.all.length} Sản Phẩm`; } },
  };
  page.pageIds = pageIds;
  return page;
};
