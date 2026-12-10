// GĐ8 — tải ẢNH GỐC của SP cho app Harvest. Extension CHỈ làm phần "gọi CDN Shopee từ trình duyệt" (cùng proxy / IP lúc cào); ghi ra
// ổ đĩa là việc của app C# (HarvestMediaService): app gọi lệnh `fetchSourceImage` MỘT ảnh mỗi lần, extension tải https://cf.shopee.vn/file/{id}
// và trả bytes dạng base64 qua kết quả của lệnh (ảnh gốc ≲ 1 MB, trần 5 MB ⇒ tin nhắn CDP ≲ 7 MB — không gom nhiều ảnh vào một tin).
// Không còn hàng đợi / đẩy Hub ở đây (GĐ9 cũ đã bỏ). Không đụng chrome.* — fetch truyền vào (test Node).
//
// Kết quả của fetchImage(id):
//   { ok:true, contentType, size, base64 }
//   { ok:false, kind:"gone",     reason }  CDN 404 / 410 hoặc mã sai luật — lỗi RIÊNG ảnh, app không thử lại;
//   { ok:false, kind:"tooLarge", reason }  ảnh > LIMITS.maxBytes — lỗi riêng ảnh;
//   { ok:false, kind:"temp",     reason }  CDN 401 / 403 / 407 / 408 / 429 / 5xx, mất mạng, quá giờ, 200 mà không phải ảnh (trang chặn),
//                                           tải dở, bị Dừng — app giữ ảnh cho lượt sau (có cầu dao ở phía app).
// Video KHÔNG đi đường này: app C# tải thẳng (CDN video công khai, file lớn không nên đi qua CDP).

/** CDN gốc của ảnh SP (không qua biến đổi / nén lại của down-vn.img.susercontent.com). */
export const CDN_BASE = "https://cf.shopee.vn/file/";

/** Luật mã ảnh (khớp LocalMediaIds.IsValidImageId của app): mã đi vào đường dẫn URL nên chặt. */
export const IMAGE_ID_RULE = /^[A-Za-z0-9][A-Za-z0-9_-]{7,127}$/;
export const isValidImageId = (id) => typeof id === "string" && IMAGE_ID_RULE.test(id);

export const LIMITS = Object.freeze({
  maxBytes: 5 * 1024 * 1024, // HarvestImageSaver.MaxImageBytes
  timeoutMs: 20_000,         // trần tải 1 ảnh từ CDN
});

/** Loại ảnh theo byte đầu: "image/jpeg" | "image/png" | "image/webp" | null. */
export function detectImageType(bytes) {
  const b = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes || []);
  if (b.length >= 3 && b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) return "image/jpeg";
  const png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
  if (b.length >= 8 && png.every((v, i) => b[i] === v)) return "image/png";
  const ascii = (from, to) => String.fromCharCode(...b.subarray(from, to));
  if (b.length >= 12 && ascii(0, 4) === "RIFF" && ascii(8, 12) === "WEBP") return "image/webp";
  return null;
}

/**
 * Phản hồi CDN khi tải ảnh: 200 ok; CHỈ 404 / 410 là lỗi riêng ảnh (ảnh không còn); còn lại (401 / 403 / 407 chặn, 408 / 429 / 5xx…)
 * là lỗi chung — CDN đang chặn / lỗi, giữ ảnh cho lượt sau.
 */
export function classifyCdn(status) {
  if (status === 200) return { kind: "ok" };
  if (status === 404 || status === 410) return { kind: "bad", reason: `CDN trả HTTP ${status}` };
  return { kind: "temp", reason: `CDN chặn / tạm lỗi (HTTP ${status})` };
}

/** Uint8Array → base64 (cắt khúc: String.fromCharCode.apply nuốt cả mảng triệu phần tử sẽ tràn stack). */
export function bytesToBase64(bytes) {
  let bin = "";
  const CHUNK = 0x8000;
  for (let i = 0; i < bytes.length; i += CHUNK) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + CHUNK));
  return btoa(bin);
}

/**
 * @param fetchImpl fetch (mặc định globalThis.fetch)
 * @param limits LIMITS (test chỉnh nhỏ)
 * @returns { fetchImage(id) → Promise<kết quả ở đầu file>, abort() → huỷ mọi ảnh đang tải (lệnh Dừng của app) }
 */
export function createImageFetcher({ fetchImpl, limits = LIMITS } = {}) {
  const doFetch = (...a) => (fetchImpl || globalThis.fetch)(...a);
  const inflight = new Set();
  let abortedByUser = false;

  /** Đọc body tối đa limits.maxBytes (không có content-length vẫn chặn được ảnh khổng lồ). → Uint8Array | { tooLarge } */
  const readCapped = async (res) => {
    const reader = res.body?.getReader?.();
    if (!reader) {
      const bytes = new Uint8Array(await res.arrayBuffer());
      return bytes.length > limits.maxBytes ? { tooLarge: bytes.length } : bytes;
    }
    const parts = [];
    let total = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      total += value.length;
      if (total > limits.maxBytes) { try { await reader.cancel(); } catch (_) {} return { tooLarge: total }; }
      parts.push(value);
    }
    const out = new Uint8Array(total);
    let at = 0;
    for (const p of parts) { out.set(p, at); at += p.length; }
    return out;
  };

  const temp = (reason) => ({ ok: false, kind: "temp", reason });

  const fetchImage = async (id) => {
    if (!isValidImageId(id)) return { ok: false, kind: "gone", reason: "mã ảnh không hợp lệ" };
    const ctrl = new AbortController();
    inflight.add(ctrl);
    abortedByUser = false;
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; ctrl.abort(); }, Math.max(1, limits.timeoutMs));
    try {
      const res = await doFetch(CDN_BASE + id, {
        method: "GET", headers: { Accept: "image/jpeg,image/png" }, credentials: "omit", signal: ctrl.signal,
      });
      const cdn = classifyCdn(res.status);
      if (cdn.kind !== "ok") {
        try { await res.body?.cancel?.(); } catch (_) {}
        return cdn.kind === "bad" ? { ok: false, kind: "gone", reason: cdn.reason } : temp(cdn.reason);
      }
      const declared = Number(res.headers?.get?.("content-length"));
      const hasDeclared = Number.isFinite(declared) && declared > 0;
      if (hasDeclared && declared > limits.maxBytes) {
        try { await res.body?.cancel?.(); } catch (_) {}
        return { ok: false, kind: "tooLarge", reason: `Ảnh quá lớn (${declared} byte > ${limits.maxBytes})` };
      }
      const body = await readCapped(res);
      if (!(body instanceof Uint8Array)) return { ok: false, kind: "tooLarge", reason: `Ảnh quá lớn (${body.tooLarge} byte > ${limits.maxBytes})` };
      if (hasDeclared && body.length !== declared) return temp(`Tải dở ảnh ${id} (${body.length}/${declared} byte)`);
      const contentType = detectImageType(body);
      // 200 mà không phải ảnh (trang chặn / xác minh trả HTML…) — CDN đang chặn, không phải lỗi của ảnh.
      if (contentType === null) return temp(`CDN trả dữ liệu không phải ảnh (${body.length} byte) — ảnh ${id}`);
      return { ok: true, contentType, size: body.length, base64: bytesToBase64(body) };
    } catch (e) {
      if (abortedByUser) return temp("Đã dừng");
      if (timedOut || e?.name === "AbortError") return temp(`Ảnh ${id}: CDN quá ${Math.round(limits.timeoutMs / 1000)} s`);
      return temp(`Không tải được ảnh ${id} từ CDN (${e?.message || e})`);
    } finally {
      clearTimeout(timer);
      inflight.delete(ctrl);
    }
  };

  const abort = () => {
    abortedByUser = true;
    for (const c of inflight) { try { c.abort(); } catch (_) {} }
  };

  return { fetchImage, abort };
}
