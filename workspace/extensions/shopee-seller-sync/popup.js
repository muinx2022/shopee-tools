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

let deleteRunning = false;
let publishRunning = false;
/** Đang xoá / đang hiển thị thì cả hai nút bắt đầu đều khoá (content cũng từ chối, đây chỉ để user thấy). */
let liveRunning = false;
const updateStartButtons = () => {
  const any = deleteRunning || publishRunning || liveRunning;
  $("delBtn").disabled = any;
  $("pubBtn").disabled = any;
  $("dlView").disabled = any;
  $("dlReconf").disabled = any;
};

/** Cập nhật theo trạng thái của content script (gọi khi mở popup và mỗi giây). */
const refreshDelete = async () => {
  let st;
  try { st = await toTab({ type: "SELLER_DELETE_STATUS" }); } catch (_) { return; }
  if (!st) return;
  $("stopBtn").hidden = !st.running;
  $("stopBtn").disabled = Boolean(st.stopping);
  $("stopBtn").textContent = st.stopping ? "Đang dừng…" : "Dừng xoá";
  deleteRunning = Boolean(st.running);
  updateStartButtons();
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
    updateStartButtons();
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

// ── Hiển thị tất cả bản nháp: cùng khuôn với xoá nhưng không gõ số — chỉ bấm Xác nhận (kèm planId của kế hoạch đang hiện). ──
const setPub = (text, ok) => { $("pubStatus").textContent = text; $("pubStatus").className = ok === undefined ? "" : ok ? "ok" : "bad"; };

let pubPlanId = null;
const showPubPlan = (s) => {
  pubPlanId = s.planId;
  $("pubSummary").textContent = s.text;
  $("pubCopy").hidden = !(s.skippedCount > 0);
  $("pubPanel").hidden = false;
};

const refreshPublish = async () => {
  let st;
  try { st = await toTab({ type: "SELLER_PUBLISH_STATUS" }); } catch (_) { return; }
  if (!st) return;
  $("pubStopBtn").hidden = !st.running;
  $("pubStopBtn").disabled = Boolean(st.stopping);
  $("pubStopBtn").textContent = st.stopping ? "Đang dừng…" : "Dừng hiển thị";
  publishRunning = Boolean(st.running);
  updateStartButtons();
  if (st.running) { setPub(st.progress || "Đang hiển thị… Đừng đóng hay F5 tab Seller Centre."); $("pubPanel").hidden = true; }
  else if (st.pending && (pubPlanId !== st.pending.planId || $("pubPanel").hidden)) showPubPlan(st.pending);
  else if (!st.pending && !$("pubPanel").hidden && pubPlanId) { $("pubPanel").hidden = true; pubPlanId = null; }
};
setInterval(refreshPublish, 1000);
refreshPublish();

$("pubBtn").addEventListener("click", async () => {
  $("pubBtn").disabled = true;
  setPub("Đang đọc toàn bộ bản nháp (mọi trang)…");
  try {
    const r = await toTab({ type: "SELLER_PUBLISH_PREPARE" });
    if (!r?.ok) setPub(`✗ ${r?.error || "Không đọc được bản nháp."}`, false);
    else if (r.empty) { $("pubPanel").hidden = true; setPub(r.text, true); }
    else { setPub(""); showPubPlan(r.summary); }
  } catch (e) {
    setPub(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    updateStartButtons();
  }
});

$("pubGo").addEventListener("click", async () => {
  $("pubGo").disabled = true;
  setPub("Đang hiển thị… Đừng đóng hay F5 tab Seller Centre.");
  try {
    const r = await toTab({ type: "SELLER_PUBLISH_CONFIRM", planId: pubPlanId });
    setPub(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
    $("pubPanel").hidden = true;
  } catch (e) {
    setPub(`Mất kết nối với trang (${e?.message || e}). Nếu đang hiển thị, lượt này vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
  } finally {
    $("pubGo").disabled = false;
    showLast();
  }
});

$("pubCancel").addEventListener("click", async () => {
  try { await toTab({ type: "SELLER_PUBLISH_CANCEL" }); } catch (_) {}
  $("pubPanel").hidden = true;
  setPub("Đã huỷ — không hiển thị gì.");
});

$("pubCopy").addEventListener("click", async () => {
  try {
    const r = await toTab({ type: "SELLER_PUBLISH_LABELS" });
    if (!r?.ok) { setPub(`✗ ${r?.error || "Không lấy được danh sách."}`, false); return; }
    await navigator.clipboard.writeText(r.labels.join(String.fromCharCode(10)));
    setPub(`Đã chép ${r.labels.length} SKU bị bỏ qua vào clipboard.`, true);
  } catch (e) { setPub(`✗ Không chép được: ${e?.message || e}`, false); }
});

$("pubStopBtn").addEventListener("click", async () => {
  try {
    const r = await toTab({ type: "SELLER_PUBLISH_STOP" });
    setPub(r?.text || "", Boolean(r?.ok));
  } catch (e) { setPub(`Không gọi được trang: ${e?.message || e}`, false); }
  refreshPublish();
});

// ── Xoá SP đang bán theo yêu cầu của app (GĐ15 đợt 2). Cùng khuôn với xoá bản nháp; mọi trạng thái nằm ở content script, popup chỉ hiển thị. ──
const setDl = (text, ok) => { $("dlStatus").textContent = text; $("dlStatus").className = ok === undefined ? "" : ok ? "ok" : "bad"; };

let dlPlanId = null;   // planId của kế hoạch đang hiện — xác nhận gửi kèm đúng id này
const showDlPlan = (s) => {
  dlPlanId = s.planId;
  $("dlSummary").textContent = s.text;
  $("dlPanel").hidden = false;
  $("dlView").hidden = true;
};

/** Dòng "App yêu cầu xoá N SP" + nút "Xem & xoá" theo lần hỏi Hub gần nhất của content script. */
const showDlRequest = (st) => {
  const q = st.queuedResults > 0;
  $("dlWarn").hidden = !q;
  if (q) $("dlWarn").textContent = `Còn ${st.queuedResults} kết quả xoá CHƯA báo được Hub — app vẫn thấy các SP đó; extension tự gửi lại ở lần mở popup / đồng bộ sau.`;
  // Lần xoá trước đã gửi POST mà chưa xác nhận được: nút đọc lại + báo Hub (không xoá thêm gì).
  const unc = st.unconfirmed ?? null;
  $("dlUnc").hidden = !unc || Boolean(st.running);
  if (unc) $("dlUncText").textContent = `Đã gửi xoá ${unc.count} SP nhưng CHƯA xác nhận được kết quả — bấm để đọc lại danh sách và báo Hub (không xoá thêm gì).`;
  const r = st.request ?? { state: "unknown" };
  const showView = r.state === "pending" && !st.running && !st.pending;
  $("dlView").hidden = !showView;
  if (st.running || st.pending) { $("dlReq").textContent = ""; return; }
  if (r.state === "pending") $("dlReq").textContent = `App yêu cầu xoá ${r.count} SP của ${r.shopName ?? ""} (shop_id ${r.shopId})${r.createdAt ? ` — tạo lúc ${fmt(Date.parse(r.createdAt) || Date.now())}` : ""}.`;
  else if (r.state === "none") $("dlReq").textContent = "Hub không có yêu cầu xoá SP nào đang chờ cho shop này (tạo trên app: màn \"Đồng bộ Shopee\").";
  else if (r.state === "error") $("dlReq").textContent = `Không hỏi được yêu cầu xoá từ Hub: ${r.error}`;
  else $("dlReq").textContent = "Đang hỏi Hub…";
};

const refreshDeleteLive = async () => {
  let st;
  try { st = await toTab({ type: "SELLER_DELLIVE_STATUS" }); } catch (_) { return; }
  if (!st) return;
  $("dlStop").hidden = !st.running;
  $("dlStop").disabled = Boolean(st.stopping);
  $("dlStop").textContent = st.stopping ? "Đang dừng…" : "Dừng xoá SP";
  liveRunning = Boolean(st.running);
  updateStartButtons();
  showDlRequest(st);
  if (st.running) { setDl(st.progress || "Đang xoá SP… Đừng đóng hay F5 tab Seller Centre."); $("dlPanel").hidden = true; }
  else if (st.pending && (dlPlanId !== st.pending.planId || $("dlPanel").hidden)) showDlPlan(st.pending);   // kế hoạch của trang đổi → panel đổi theo
  else if (!st.pending && !$("dlPanel").hidden && dlPlanId) { $("dlPanel").hidden = true; dlPlanId = null; }   // kế hoạch hết hạn / đã huỷ ở nơi khác
};
setInterval(refreshDeleteLive, 1000);
// Mở popup: hỏi Hub một lần (content script cũng hỏi khi vào trang) rồi hiện trạng thái.
toTab({ type: "SELLER_DELLIVE_CHECK" }).catch(() => {}).finally(refreshDeleteLive);

$("dlView").addEventListener("click", async () => {
  $("dlView").disabled = true;
  setDl("Đang hỏi Hub và đọc toàn bộ SP đang hoạt động (mọi trang)…");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_PREPARE" });
    if (!r?.ok) setDl(`✗ ${r?.error || "Không chuẩn bị được yêu cầu xoá."}`, false);
    else if (r.none || r.empty) setDl(r.text, true);
    else { setDl(""); showDlPlan(r.summary); }
  } catch (e) {
    setDl(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    updateStartButtons();
    refreshDeleteLive();
  }
});

$("dlGo").addEventListener("click", async () => {
  const typed = $("dlTyped").value;
  $("dlGo").disabled = true;
  setDl("Đang xoá SP… Đừng đóng hay F5 tab Seller Centre.");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_CONFIRM", typed, planId: dlPlanId });
    setDl(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
    if (!r?.typedMismatch) { $("dlPanel").hidden = true; $("dlTyped").value = ""; dlPlanId = null; }
  } catch (e) {
    setDl(`Mất kết nối với trang (${e?.message || e}). Nếu đang xoá, lượt xoá vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
  } finally {
    $("dlGo").disabled = false;
    showLast();
    refreshDeleteLive();
  }
});

$("dlCancel").addEventListener("click", async () => {
  // Chữ hiện ra lấy từ TRẢ LỜI của content: đang xoá thì Huỷ = Dừng ("Đang xoá — Huỷ đã chuyển thành Dừng xoá…"), chưa xoá thì "Đã huỷ — không xoá gì." — KHÔNG cố định.
  let text = null;
  let ok = true;
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_CANCEL" });
    text = r?.text ?? null;
    ok = Boolean(r?.ok);
  } catch (e) {
    text = `Không gọi được trang (${e?.message || e}) — không biết lượt xoá đã dừng chưa; mở lại popup để xem tiến độ.`;
    ok = false;
  }
  $("dlPanel").hidden = true;
  $("dlTyped").value = "";
  dlPlanId = null;
  setDl(text ?? "Không có phản hồi từ trang — mở lại popup để xem trạng thái.", text === null ? false : ok);
  refreshDeleteLive();
});

$("dlReconf").addEventListener("click", async () => {
  $("dlReconf").disabled = true;
  setDl("Đang đọc lại danh sách đang bán + bản nháp để xác nhận lần xoá trước (không xoá thêm gì)…");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_RECONFIRM" });
    setDl(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
  } catch (e) {
    setDl(`Mất kết nối với trang (${e?.message || e}). Nếu đang đọc lại, lượt này vẫn chạy trong tab — mở lại popup để xem.`, false);
  } finally {
    updateStartButtons();
    refreshDeleteLive();
  }
});

$("dlStop").addEventListener("click", async () => {
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_STOP" });
    setDl(r?.text || "", Boolean(r?.ok));
  } catch (e) { setDl(`Không gọi được trang: ${e?.message || e}`, false); }
  refreshDeleteLive();
});
