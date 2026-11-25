// Popup: nút "Đồng bộ SP" cho tab Seller Centre đang mở (gửi lệnh tới content script của tab) + kết quả lần gần nhất.
const $ = (id) => document.getElementById(id);

const setStatus = (text, ok) => {
  $("status").textContent = text;
  $("status").className = ok === undefined ? "" : ok ? "ok" : "bad";
};

const fmt = (ms) => new Date(ms).toLocaleString("vi-VN");

const showLast = async () => {
  const last = (await chrome.storage.local.get("lastSync")).lastSync;
  if (!last) { $("last").textContent = "Chưa đồng bộ lần nào trên trình duyệt này."; return; }
  const s = last.stats;
  $("last").textContent = `Lần gần nhất: ${fmt(last.at)} — ${last.ok ? "thành công" : "LỖI"}` +
    (last.shopId ? `\nShop: ${last.shopName ?? ""} (shop_id ${last.shopId})` : "") +
    (s ? `\n${s.live} đang hoạt động, ${s.draft} bản nháp, ${s.unreadable} không đọc được, ${s.noSku} không có SKU` : "") +
    (last.gone !== null && last.gone !== undefined ? `\nHub đánh dấu ${last.gone} SP không còn` : "") +
    (last.durationMs ? ` · đọc ${(last.durationMs / 1000).toFixed(1)} giây` : "") +
    (last.reason ? `\nLý do: ${last.reason}` : "");
};

$("syncBtn").addEventListener("click", async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  if (!tab?.url?.startsWith("https://banhang.shopee.vn/")) {
    setStatus("Tab đang mở không phải Seller Centre (banhang.shopee.vn) — mở trang của shop rồi bấm lại.", false);
    return;
  }
  $("syncBtn").disabled = true;
  setStatus("Đang đồng bộ… (có thể đóng popup — tiến độ hiện ở nút nổi góc dưới trái trang)");
  try {
    const r = await chrome.tabs.sendMessage(tab.id, { type: "SELLER_SYNC_RUN" });
    // Trang đang có lượt khác chạy / lỗi trước khi chạy: content trả { ok:false, error } — hiện đúng lỗi đó.
    setStatus(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
  } catch (e) {
    setStatus(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    $("syncBtn").disabled = false;
    showLast();
  }
});

$("optBtn").addEventListener("click", () => chrome.runtime.openOptionsPage());

showLast();

// ── Xoá tất cả bản nháp (GĐ14). Mọi trạng thái (kế hoạch chờ xác nhận, tiến độ, Dừng) nằm ở content script — popup đóng / mở lại vẫn thấy. ──
const activeTab = async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab?.url?.startsWith("https://banhang.shopee.vn/") ? tab : null;
};
const toTab = async (message) => {
  const tab = await activeTab();
  if (!tab) throw new Error("Tab đang mở không phải Seller Centre (banhang.shopee.vn).");
  return chrome.tabs.sendMessage(tab.id, message);
};
const setDel = (text, ok) => { $("delStatus").textContent = text; $("delStatus").className = ok === undefined ? "" : ok ? "ok" : "bad"; };

let planId = null;   // planId của kế hoạch đang hiện — xác nhận gửi kèm đúng id này (khác kế hoạch hiện tại của trang thì bị từ chối)
const showPlan = (s) => {
  planId = s.planId;
  const NL = String.fromCharCode(10);
  $("delSummary").textContent = [`Xoá ${s.count} bản nháp của ${s.shopName ?? ""} (shop_id ${s.shopId})?`, ...s.preview.map((n) => `• ${n}`),
    ...(s.count > s.preview.length ? ["…"] : []), ...(s.unreadable > 0 ? [`${s.unreadable} dòng không đọc được id — sẽ KHÔNG bị xoá`] : []),
    ...(s.excludedLive > 0 ? [`${s.excludedLive} bản nháp trùng id SP đang hoạt động — đã LOẠI khỏi kế hoạch`] : []), `KHÔNG hoàn tác được. Gõ ${s.count} để xác nhận:`].join(NL);
  $("delPanel").hidden = false;
};

/** Cập nhật theo trạng thái của content script (gọi khi mở popup và mỗi giây). */
const refreshDelete = async () => {
  let st;
  try { st = await toTab({ type: "SELLER_DELETE_STATUS" }); } catch (_) { return; }
  if (!st) return;
  $("stopBtn").hidden = !st.running;
  $("stopBtn").disabled = Boolean(st.stopping);
  $("stopBtn").textContent = st.stopping ? "Đang dừng…" : "Dừng xoá";
  $("delBtn").disabled = st.running;
  if (st.running) { setDel(st.progress || "Đang xoá… Đừng đóng hay F5 tab Seller Centre."); $("delPanel").hidden = true; }
  else if (st.pending && (planId !== st.pending.planId || $("delPanel").hidden)) showPlan(st.pending);   // kế hoạch của trang đổi → panel đổi theo
  else if (!st.pending && !$("delPanel").hidden && planId) { $("delPanel").hidden = true; planId = null; }   // kế hoạch hết hạn / đã huỷ ở nơi khác
};
setInterval(refreshDelete, 1000);
refreshDelete();

$("delBtn").addEventListener("click", async () => {
  $("delBtn").disabled = true;
  setDel("Đang đọc toàn bộ bản nháp (mọi trang)…");
  try {
    const r = await toTab({ type: "SELLER_DELETE_PREPARE" });
    if (!r?.ok) setDel(`✗ ${r?.error || "Không đọc được bản nháp."}`, false);
    else if (r.empty) setDel(r.text, true);
    else { setDel(""); showPlan(r.summary); }
  } catch (e) {
    setDel(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    $("delBtn").disabled = false;
  }
});

$("delGo").addEventListener("click", async () => {
  const typed = $("delTyped").value;
  $("delGo").disabled = true;
  setDel("Đang xoá… Đừng đóng hay F5 tab Seller Centre.");
  try {
    const r = await toTab({ type: "SELLER_DELETE_CONFIRM", typed, planId });
    setDel(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
    if (!r?.typedMismatch) { $("delPanel").hidden = true; $("delTyped").value = ""; }
  } catch (e) {
    setDel(`Mất kết nối với trang (${e?.message || e}). Nếu đang xoá, lượt xoá vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
  } finally {
    $("delGo").disabled = false;
    showLast();
  }
});

$("delCancel").addEventListener("click", async () => {
  try { await toTab({ type: "SELLER_DELETE_CANCEL" }); } catch (_) {}
  $("delPanel").hidden = true;
  $("delTyped").value = "";
  setDel("Đã huỷ — không xoá gì.");
});

$("stopBtn").addEventListener("click", async () => {
  try {
    const r = await toTab({ type: "SELLER_DELETE_STOP" });
    setDel(r?.text || "", Boolean(r?.ok));
  } catch (e) { setDel(`Không gọi được trang: ${e?.message || e}`, false); }
  refreshDelete();
});

