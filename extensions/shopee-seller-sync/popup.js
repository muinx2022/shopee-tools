// Popup: nút "Đồng bộ SP" cho tab Seller Centre đang mở (gửi lệnh tới content script của tab) + kết quả lần gần nhất.
// Bố trí (khớp nút nổi trong content.js): 1 Đồng bộ + ô KẾT QUẢ CHUNG ngay dưới → 2 "Yêu cầu từ app" (ẩn khi không có việc) → 3 Bản nháp: Hiển thị (xanh) → 3b Video: Gắn video (chàm) → 4 Vùng nguy hiểm: Xoá bản nháp (đỏ).
// Mọi thao tác ghi kết quả vào MỘT ô duy nhất (#result) — không để chữ kết quả lẫn giữa các nút.
const $ = (id) => document.getElementById(id);

const setStatus = (text, ok) => {
  $("result").textContent = text;
  $("result").className = ok === undefined ? "" : ok ? "ok" : "bad";
};

// Trang chọn shop ("list shop", /portal/shop) = CHƯA mở shop nào: Seller Centre giữ "shop hiện tại" ở server (dính) nên thao tác ở đây sẽ tác động lên shop mở lần cuối ⇒ khoá mọi nút BẮT ĐẦU việc (nút Dừng giữ nguyên).
// Hàm thuần: BẢN SAO y hệt trong content.js (popup là module nên không import chung được với content script) — test khoá hai bản khớp nhau.
const dangOTrangChonShop = (url) => {
  let u;
  try { u = new URL(String(url)); } catch (_) { return false; }
  if (u.hostname !== "banhang.shopee.vn") return false;
  if (/^\d+$/.test(u.searchParams.get("cnsc_shop_id") ?? "")) return false;
  return /^\/portal\/shop\/?$/.test(u.pathname);
};
const NO_SHOP_HINT = "Chọn một shop trong danh sách để thao tác.";
const START_IDS = ["syncBtn", "vidBtn", "delBtn", "pubBtn", "dlView", "dlReconf", "dlCheck", "vidGo", "delGo", "pubGo", "dlGo"];
let noShop = false;
/** Đọc URL tab đang mở (lúc mở popup và mỗi giây): ở trang chọn shop thì khoá các nút bắt đầu + hiện gợi ý (các chỗ khác bật lại nút thì lần kế tiếp khoá lại). */
const applyNoShop = async () => {
  let tab;
  try { [tab] = await chrome.tabs.query({ active: true, currentWindow: true }); } catch (_) { return; }
  noShop = dangOTrangChonShop(tab?.url);
  if (noShop) {
    for (const id of START_IDS) $(id).disabled = true;
    if (!$("result").textContent) setStatus(NO_SHOP_HINT);
  } else if ($("result").textContent === NO_SHOP_HINT) setStatus("");
};

// Sau thao tác THÀNH CÔNG trọn vẹn, content script tự tải lại trang Seller Centre (~1,5 giây sau khi trả lời): response có `reloading:true`. Trong một CỬA SỔ NGẮN sau đó
// (RELOAD_GRACE_MS) mất kết nối tạm với content script là bình thường — không báo lỗi đỏ. Hết cửa sổ thì lỗi kết nối là lỗi thật (cờ KHÔNG dính suốt phiên popup, và không có mẫu
// lỗi nào tự động bị coi là "đang tải lại" — "Receiving end does not exist" ngoài cửa sổ nghĩa là tab chưa F5 sau khi cập nhật extension).
const RELOAD_GRACE_MS = 15_000;
let reloadingSince = 0;
const RELOADING_NOTE = "\nĐang tải lại trang Seller Centre…";
const LOST_MSG = "Trang Seller Centre đang tải lại hoặc vừa mất kết nối — mở lại popup sau vài giây để xem trạng thái.";
/** Chữ kết quả từ response của content (+ dòng "Đang tải lại…" nếu sắp tải lại). */
const resultText = (r, fallback = "Không có phản hồi.") => {
  const base = r?.text || (r?.error ? `✗ ${r.error}` : fallback);
  if (r?.reloading) { reloadingSince = Date.now(); return base + RELOADING_NOTE; }
  return base;
};
const connLost = () => reloadingSince > 0 && Date.now() - reloadingSince <= RELOAD_GRACE_MS;

const fmt = (ms) => new Date(ms).toLocaleString("vi-VN");

const showLast = async () => {
  const last = (await chrome.storage.local.get("lastSync")).lastSync;
  if (!last) { $("last").textContent = "Chưa đồng bộ lần nào trên trình duyệt này."; return; }
  const s = last.stats;
  $("last").textContent = `Lần gần nhất: ${fmt(last.at)} — ${last.ok ? "thành công" : "LỖI"}` +
    (last.shopId ? `\nShop: ${last.shopName ?? ""} (shop_id ${last.shopId})` : "") +
    (s ? `\n${s.live} đang hoạt động, ${s.draft} bản nháp${s.violation || s.reviewing ? `, ${s.violation ?? 0} vi phạm, ${s.reviewing ?? 0} chờ duyệt` : ""}, ${s.unreadable} không đọc được, ${s.noSku} không có SKU` : "") +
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
    setStatus(resultText(r), Boolean(r?.ok));
  } catch (e) {
    if (connLost(e)) setStatus(LOST_MSG);
    else setStatus(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    $("syncBtn").disabled = false;
    showLast();
  }
});

$("optBtn").addEventListener("click", () => chrome.runtime.openOptionsPage());

applyNoShop();
setInterval(applyNoShop, 1000);

showLast();

// ── Xoá bản nháp (GĐ14). Mọi trạng thái (kế hoạch chờ xác nhận, tiến độ, Dừng) nằm ở content script — popup đóng / mở lại vẫn thấy. ──
const activeTab = async () => {
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  return tab?.url?.startsWith("https://banhang.shopee.vn/") ? tab : null;
};
const toTab = async (message) => {
  const tab = await activeTab();
  if (!tab) throw new Error("Tab đang mở không phải Seller Centre (banhang.shopee.vn).");
  return chrome.tabs.sendMessage(tab.id, message);
};
const setDel = setStatus;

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
/** Đang có lượt gắn video (lượt do background giữ, chạy qua nhiều trang — popup chỉ hỏi qua content script của tab đang mở). */
let videoRunning = false;
const updateStartButtons = () => {
  const any = deleteRunning || publishRunning || liveRunning || videoRunning || noShop;
  $("vidBtn").disabled = any;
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
    setDel(resultText(r), Boolean(r?.ok));
    if (!r?.typedMismatch) { $("delPanel").hidden = true; $("delTyped").value = ""; }
  } catch (e) {
    if (connLost(e)) setDel(LOST_MSG);
    else setDel(`Mất kết nối với trang (${e?.message || e}). Nếu đang xoá, lượt xoá vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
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

// ── Hiển thị bản nháp: cùng khuôn với xoá nhưng không gõ số — chỉ bấm Xác nhận (kèm planId của kế hoạch đang hiện). ──
const setPub = setStatus;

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
  if (st.running) { setPub(st.progress || "Đang hiển thị… (trang Bản nháp sẽ tự tải lại nhiều lần — đừng đóng tab)"); $("pubPanel").hidden = true; }
  else if (st.pending && (pubPlanId !== st.pending.planId || $("pubPanel").hidden)) showPubPlan(st.pending);
  else if (!st.pending && !$("pubPanel").hidden && pubPlanId) { $("pubPanel").hidden = true; pubPlanId = null; }
};
setInterval(refreshPublish, 1000);
refreshPublish();

$("pubBtn").addEventListener("click", async () => {
  $("pubBtn").disabled = true;
  setPub("Đang chuẩn bị…");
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
  setPub("Đang bắt đầu hiển thị… (trang Bản nháp sẽ tự tải lại nhiều lần — đừng đóng tab)");
  try {
    const r = await toTab({ type: "SELLER_PUBLISH_CONFIRM", planId: pubPlanId });
    setPub(resultText(r), Boolean(r?.ok));
    $("pubPanel").hidden = true;
  } catch (e) {
    if (connLost(e)) setPub(LOST_MSG);
    else setPub(`Mất kết nối với trang (${e?.message || e}). Nếu đang hiển thị, lượt này vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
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
const setDl = setStatus;

let dlPlanId = null;   // planId của kế hoạch đang hiện — xác nhận gửi kèm đúng id này
const showDlPlan = (s) => {
  dlPlanId = s.planId;
  $("dlSummary").textContent = s.text;
  $("dlTyped").hidden = s.oneClick === true;   // chỉ đòi gõ số khi Product Man chưa xác nhận đủ số lượng (content quyết định, popup chỉ hiển thị)
  $("dlTyped").value = "";
  $("dlPanel").hidden = false;
  $("dlView").hidden = true;
};

/** Đang ở chế độ im lặng của app check đơn (HUB_INFO) — chỉ đổi câu cảnh báo hàng đợi kết quả xoá. */
let quietUi = false;
/** Dòng "App yêu cầu xoá N SP" + nút "Xoá các SP đã chọn" theo lần hỏi Hub gần nhất của content script. */
const showDlRequest = (st) => {
  const q = st.queuedResults > 0;
  $("dlWarn").hidden = !q;
  if (q) $("dlWarn").textContent = quietUi
    ? `Còn ${st.queuedResults} kết quả xoá chưa gửi được lên Hub — đừng đóng cửa sổ; bấm Đồng bộ SP / Kiểm yêu cầu xoá để gửi lại.`   // bản chép extension của app check đơn mất cùng cửa sổ: đóng là mất hàng đợi
    : `Còn ${st.queuedResults} kết quả xoá CHƯA báo được Hub — app vẫn thấy các SP đó; extension tự gửi lại ở lần mở popup / đồng bộ sau.`;
  // Lần xoá trước đã gửi POST mà chưa xác nhận được: nút đọc lại + báo Hub (không xoá thêm gì).
  const unc = st.unconfirmed ?? null;
  $("dlUnc").hidden = !unc || Boolean(st.running);
  if (unc) $("dlUncText").textContent = `Đã gửi xoá ${unc.count} SP nhưng CHƯA xác nhận được kết quả — bấm để đọc lại danh sách và báo Hub (không xoá thêm gì).`;
  const r = st.request ?? { state: "unknown" };
  const showView = r.state === "pending" && !st.running && !st.pending;
  $("dlView").hidden = !showView;
  // Khối "Yêu cầu từ app" CHỈ hiện khi có việc: yêu cầu đang chờ, lần xoá chưa xác nhận, kết quả chưa báo được Hub, đang có kế hoạch / lượt chạy, hoặc Hub báo lỗi cần user đọc (vd cảnh báo dữ liệu).
  $("reqZone").hidden = !(showView || unc || q || st.running || st.pending || r.state === "error");
  if (st.running || st.pending) { $("dlReq").textContent = ""; return; }
  if (r.state === "pending") $("dlReq").textContent = `${r.mode === "manual" ? "Xoá THỦ CÔNG theo yêu cầu app (không kiểm số bán)" : "Xoá SP không bán được theo yêu cầu app"}: ${r.count} SP của ${r.shopName ?? ""} (shop_id ${r.shopId})${r.createdAt ? ` — tạo lúc ${fmt(Date.parse(r.createdAt) || Date.now())}` : ""}.`;
  else if (r.state === "error") $("dlReq").textContent = `Không hỏi được yêu cầu xoá từ Hub: ${r.error}`;
  else $("dlReq").textContent = "";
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
// Mở popup: hỏi Hub một lần (content script cũng hỏi khi vào trang) rồi hiện trạng thái. Chế độ im lặng (app check đơn bật, app-config.json): KHÔNG tự hỏi — hiện nút "Kiểm yêu cầu xoá";
// cấu hình Hub do app cấp thì ghi rõ nguồn + URL (để khỏi tưởng chưa cấu hình). Hỏi background (HUB_INFO — chỉ đọc file cục bộ, không token); không trả lời → như cũ.
(async () => {
  let info = {};
  try { info = (await chrome.runtime.sendMessage({ type: "HUB_INFO" })) ?? {}; } catch (_) { /* background không trả lời */ }
  if (info.text) { $("hubSrc").textContent = info.text; $("hubSrc").hidden = false; }
  if (info.quiet === true) { quietUi = true; $("dlCheck").hidden = false; refreshDeleteLive(); return; }
  toTab({ type: "SELLER_DELLIVE_CHECK" }).catch(() => {}).finally(refreshDeleteLive);
})();

// Nút "Kiểm yêu cầu xoá" (chỉ hiện ở chế độ im lặng): hỏi Hub NGAY khi bấm. Có yêu cầu thì khối "Yêu cầu từ app" tự hiện (refreshDeleteLive).
$("dlCheck").addEventListener("click", async () => {
  $("dlCheck").disabled = true;
  setStatus("Đang hỏi Hub có yêu cầu xoá SP của shop này không…");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_CHECK" });
    const st = r?.request?.state;
    if (r?.skipped) setStatus("Trang đang bận một thao tác khác — thử lại sau khi xong.", false);
    else if (st === "pending") setStatus("Hub CÓ yêu cầu xoá SP của shop này — xem khối \"Yêu cầu từ app\" bên dưới.", true);
    else if (st === "none") setStatus("Hub không có yêu cầu xoá SP nào cho shop này.", true);
    else if (st === "error") setStatus(`Không hỏi được Hub: ${r.request.error}`, false);
    else setStatus("Không rõ kết quả — thử lại.", false);
  } catch (e) {
    setStatus(`Không gọi được trang (${e?.message || e}) — mở Seller Centre của shop (banhang.shopee.vn) rồi bấm lại.`, false);
  } finally {
    $("dlCheck").disabled = false;
    refreshDeleteLive();
  }
});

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

// "Xác nhận" (nút đỏ): kế hoạch một chạm thì KHÔNG gõ lại số (đã gõ ở Product Man); không thì gửi kèm số user gõ (content kiểm khớp). Xác nhận gắn với ĐÚNG kế hoạch đang hiện (planId).
$("dlGo").addEventListener("click", async () => {
  $("dlGo").disabled = true;
  setDl("Đang xoá SP… Đừng đóng hay F5 tab Seller Centre.");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_CONFIRM", planId: dlPlanId, typed: $("dlTyped").value });
    setDl(resultText(r), Boolean(r?.ok));
    if (!r?.typedMismatch) { $("dlPanel").hidden = true; dlPlanId = null; $("dlTyped").value = ""; }
  } catch (e) {
    if (connLost(e)) setDl(LOST_MSG);
    else setDl(`Mất kết nối với trang (${e?.message || e}). Nếu đang xoá, lượt xoá vẫn chạy trong tab — mở lại popup để xem tiến độ.`, false);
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
  dlPlanId = null;
  setDl(text ?? "Không có phản hồi từ trang — mở lại popup để xem trạng thái.", text === null ? false : ok);
  refreshDeleteLive();
});

$("dlReconf").addEventListener("click", async () => {
  $("dlReconf").disabled = true;
  setDl("Đang đọc lại danh sách đang bán + bản nháp để xác nhận lần xoá trước (không xoá thêm gì)…");
  try {
    const r = await toTab({ type: "SELLER_DELLIVE_RECONFIRM" });
    setDl(resultText(r), Boolean(r?.ok));
  } catch (e) {
    if (connLost(e)) setDl(LOST_MSG);
    else setDl(`Mất kết nối với trang (${e?.message || e}). Nếu đang đọc lại, lượt này vẫn chạy trong tab — mở lại popup để xem.`, false);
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

// ── Gắn video (GĐ11b). Lượt do BACKGROUND giữ (qua nhiều lần chuyển trang); popup hỏi qua content script của tab đang mở (SELLER_VIDEO_STATUS) — đóng / mở popup vẫn thấy tiến độ và báo cáo. ──
const setVid = setStatus;

let vidPlanId = null;
let shownReportAt = 0;
let wasVideoRunning = false;
/** Báo cáo lượt cuối chỉ tự hiện nếu còn mới (≤ 30 phút) hoặc vừa chạy xong lúc popup đang mở — không dán báo cáo cũ lên ô kết quả mỗi lần mở popup. */
const REPORT_FRESH_MS = 30 * 60_000;
const showVidPlan = (s) => {
  if (vidPlanId !== s.planId) $("vidAuto").checked = true;       // kế hoạch mới: mặc định tự chạy tiếp các đợt sau (user bỏ tick nếu chỉ muốn một đợt)
  vidPlanId = s.planId;
  $("vidAutoRow").hidden = s.count === 0;
  $("vidSummary").textContent = s.text;
  $("vidGo").hidden = s.count === 0;
  $("vidCopy").hidden = !(s.skippedCount > 0);
  $("vidPanel").hidden = false;
};

const refreshVideo = async () => {
  let st;
  try { st = await toTab({ type: "SELLER_VIDEO_STATUS" }); } catch (_) { return; }
  if (!st) return;
  $("vidStopBtn").hidden = !st.running;
  $("vidStopBtn").disabled = Boolean(st.stopping);
  $("vidStopBtn").textContent = st.stopping ? "Đang dừng…" : "Dừng gắn video";
  videoRunning = Boolean(st.running);
  updateStartButtons();
  $("vidErrBtn").hidden = Boolean(st.running) || !(st.report?.errorCount > 0);
  $("vidUnvBtn").hidden = Boolean(st.running) || !(st.report?.unverified > 0);
  if (st.running) { setVid(st.progress || "Đang gắn video… Đừng đóng tab Seller Centre."); $("vidPanel").hidden = true; }
  else if (st.pending && (vidPlanId !== st.pending.planId || $("vidPanel").hidden)) showVidPlan(st.pending);
  else if (!st.pending && !$("vidPanel").hidden && vidPlanId) { $("vidPanel").hidden = true; vidPlanId = null; }
  if (!st.running && st.report && st.report.at !== shownReportAt) {
    shownReportAt = st.report.at;
    if (wasVideoRunning || Date.now() - st.report.at <= REPORT_FRESH_MS) setVid(st.report.text, st.report.failed === 0 && st.report.notDone === 0);
  }
  wasVideoRunning = Boolean(st.running);
};
setInterval(refreshVideo, 1000);
refreshVideo();

$("vidBtn").addEventListener("click", async () => {
  $("vidBtn").disabled = true;
  setVid("Đang đọc SP đang bán + bản nháp rồi hỏi app Shopee Upload về video…");
  try {
    const r = await toTab({ type: "SELLER_VIDEO_PREPARE" });
    if (!r?.ok) setVid(`✗ ${r?.error || "Không lập được kế hoạch gắn video."}`, false);
    else { setVid(""); showVidPlan(r.summary); }
  } catch (e) {
    setVid(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    updateStartButtons();
  }
});

$("vidGo").addEventListener("click", async () => {
  $("vidGo").disabled = true;
  try {
    const r = await toTab({ type: "SELLER_VIDEO_CONFIRM", planId: vidPlanId, autoContinue: $("vidAuto").checked });
    setVid(r?.text || (r?.error ? `✗ ${r.error}` : "Không có phản hồi."), Boolean(r?.ok));
    if (r?.ok) { $("vidPanel").hidden = true; vidPlanId = null; }
  } catch (e) {
    setVid(`Không gọi được trang (${e?.message || e}) — tải lại trang Seller Centre (F5) rồi bấm lại.`, false);
  } finally {
    $("vidGo").disabled = false;
    refreshVideo();
  }
});

$("vidCancel").addEventListener("click", async () => {
  try { await toTab({ type: "SELLER_VIDEO_CANCEL" }); } catch (_) {}
  $("vidPanel").hidden = true;
  vidPlanId = null;
  setVid("Đã huỷ — không gắn video.");
});

const copyVid = async (which, what) => {
  try {
    const r = await toTab({ type: "SELLER_VIDEO_LABELS", which });
    if (!r?.ok) { setVid(`✗ ${r?.error || "Không lấy được danh sách."}`, false); return; }
    await navigator.clipboard.writeText(r.lines.join(String.fromCharCode(10)));
    setVid(`Đã chép ${r.lines.length} dòng (${what}) vào clipboard.`, true);
  } catch (e) { setVid(`✗ Không chép được: ${e?.message || e}`, false); }
};
$("vidCopy").addEventListener("click", () => copyVid("skipped", "SP bị bỏ qua"));
$("vidErrBtn").addEventListener("click", () => copyVid("errors", "SP lỗi"));
$("vidUnvBtn").addEventListener("click", () => copyVid("unverified", "SP chưa xác minh"));

$("vidStopBtn").addEventListener("click", async () => {
  try {
    const r = await toTab({ type: "SELLER_VIDEO_STOP" });
    setVid(r?.text || "", Boolean(r?.ok));
  } catch (e) { setVid(`Không gọi được trang: ${e?.message || e}`, false); }
  refreshVideo();
});
