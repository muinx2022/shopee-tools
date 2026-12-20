// Chạy world MAIN, document_start, mọi frame của banhang.shopee.vn.
// Shopee gọi showSaveFilePicker() ngay trong cú click "Tải về" — hộp Save As của Windows hiện ra
// TRƯỚC khi có file. Phải thay hàm này TRƯỚC khi JS của trang giữ tham chiếu gốc.
(function () {
  if (window.__pmBatXlsx) return;
  window.__pmXlsx = null;
  window.__pmGiuBlob = new Set();

  const raB64 = (buf) => {
    const u8 = buf instanceof Uint8Array ? buf : new Uint8Array(buf);
    let s = "";
    const buoc = 0x6000;
    for (let i = 0; i < u8.length; i += buoc) {
      const slice = u8.subarray(i, i + buoc);
      const arr = new Array(slice.length);
      for (let j = 0; j < slice.length; j++) arr[j] = slice[j];
      s += String.fromCharCode.apply(null, arr);
    }
    return btoa(s);
  };

  const thanhBuf = async (chunk) => {
    if (chunk == null) return new ArrayBuffer(0);
    if (typeof chunk === "string") return new TextEncoder().encode(chunk).buffer;
    if (chunk instanceof ArrayBuffer) return chunk;
    if (ArrayBuffer.isView(chunk)) {
      return chunk.buffer.slice(chunk.byteOffset, chunk.byteOffset + chunk.byteLength);
    }
    if (typeof Blob !== "undefined" && chunk instanceof Blob) return await chunk.arrayBuffer();
    if (typeof chunk.arrayBuffer === "function") return await chunk.arrayBuffer();
    return new ArrayBuffer(0);
  };

  const laMauXlsx = (opts) => {
    const name = String((opts && opts.suggestedName) || "");
    if (/\.xlsx$/i.test(name)) return true;
    const types = (opts && opts.types) || [];
    for (let i = 0; i < types.length; i++) {
      const accept = (types[i] && types[i].accept) || {};
      const keys = Object.keys(accept);
      for (let k = 0; k < keys.length; k++) {
        if (/sheet|excel|spreadsheet/i.test(keys[k])) return true;
        const exts = accept[keys[k]];
        if (Array.isArray(exts) && exts.some((e) => String(e).toLowerCase() === ".xlsx")) return true;
      }
    }
    return false;
  };

  const tayCam = (opts) => {
    const name = String((opts && opts.suggestedName) || "template.xlsx");
    const pieces = [];
    let pos = 0;
    let daXong = false;
    const gop = async () => {
      if (daXong) return;
      daXong = true;
      let n = 0;
      for (let i = 0; i < pieces.length; i++) n = Math.max(n, pieces[i].at + pieces[i].buf.byteLength);
      const out = new Uint8Array(n);
      for (let i = 0; i < pieces.length; i++) out.set(new Uint8Array(pieces[i].buf), pieces[i].at);
      window.__pmXlsx = { name, b64: raB64(out) };
    };
    const nhan = async (data) => {
      let chunk = data;
      let at = pos;
      if (data && typeof data === "object" && typeof data.type === "string") {
        if (data.type === "seek") { pos = data.position || 0; return; }
        if (data.type === "truncate") return;
        if (data.type === "write") {
          chunk = data.data;
          at = data.position != null ? data.position : pos;
        }
      }
      const buf = await thanhBuf(chunk);
      pieces.push({ at, buf });
      pos = at + buf.byteLength;
    };
    const writable = {
      write: (data) => nhan(data),
      seek: (p) => { pos = p || 0; return Promise.resolve(); },
      truncate: () => Promise.resolve(),
      close: () => gop(),
      abort: () => Promise.resolve(),
    };
    return {
      kind: "file",
      name,
      createWritable: () => Promise.resolve(writable),
      getFile: () => Promise.resolve(typeof File !== "undefined" ? new File([], name) : { name }),
    };
  };

  const gocPicker = typeof window.showSaveFilePicker === "function"
    ? window.showSaveFilePicker.bind(window)
    : null;
  const thayPicker = function (opts) {
    if (!laMauXlsx(opts)) {
      if (gocPicker) return gocPicker(opts);
      return Promise.reject(new DOMException("The user aborted a request.", "AbortError"));
    }
    return Promise.resolve(tayCam(opts));
  };
  try { window.showSaveFilePicker = thayPicker; } catch (_) {}
  try { if (typeof Window !== "undefined") Window.prototype.showSaveFilePicker = thayPicker; } catch (_) {}

  try {
    const gocRevoke = URL.revokeObjectURL.bind(URL);
    URL.revokeObjectURL = function (u) {
      if (window.__pmGiuBlob && window.__pmGiuBlob.has(String(u || ""))) return;
      return gocRevoke(u);
    };
    const laNeo = (a) => {
      if (!a || String(a.tagName || "").toUpperCase() !== "A") return false;
      const ten = String(a.getAttribute("download") || "");
      const href = String(a.href || "");
      return /\.xlsx(\?|$)/i.test(ten) || /\.xlsx(\?|$)/i.test(href);
    };
    const batNeo = (a) => {
      const href = String(a.href || "");
      const name = String(a.getAttribute("download") || "template.xlsx").trim() || "template.xlsx";
      if (!href || window.__pmXlsxDang) return;
      window.__pmXlsxDang = true;
      if (href.startsWith("blob:")) window.__pmGiuBlob.add(href);
      fetch(href).then((r) => r.arrayBuffer()).then((buf) => {
        window.__pmXlsx = { name, b64: raB64(buf) };
      }).catch((e) => {
        window.__pmXlsx = { error: String((e && e.message) || e) };
      }).finally(() => {
        window.__pmXlsxDang = false;
        if (href.startsWith("blob:")) {
          window.__pmGiuBlob.delete(href);
          try { gocRevoke(href); } catch (_) {}
        }
      });
    };
    const gocClick = HTMLAnchorElement.prototype.click;
    HTMLAnchorElement.prototype.click = function () {
      if (laNeo(this)) { batNeo(this); return; }
      return gocClick.apply(this, arguments);
    };
    const gocDispatch = EventTarget.prototype.dispatchEvent;
    EventTarget.prototype.dispatchEvent = function (ev) {
      if (laNeo(this) && ev && ev.type === "click") {
        try { ev.preventDefault(); } catch (_) {}
        batNeo(this);
        return true;
      }
      return gocDispatch.apply(this, arguments);
    };
  } catch (_) {}

  window.__pmBatXlsx = true;
})();
