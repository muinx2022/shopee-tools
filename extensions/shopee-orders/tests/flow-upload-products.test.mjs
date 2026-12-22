// flow-upload-products.js — Tự động Upload sản phẩm lên Đăng Hàng Loạt của Shopee:
//  - mở /portal/product-mass/import/download → bấm tab "Đăng lên" → chọn từng file .xlsx
//  - chờ 15–20s sau mỗi lần chọn, tối đa 5 file đang xử lý cùng lúc, chờ tất cả file của shop xử lý xong mới kết thúc.
import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { dungMoiTruong, batGoi, nap, GOC } from "./moi-truong.mjs";

const st = dungMoiTruong();
const b = await batGoi();
const up = await nap("flow-upload-products.js");
const { ctx } = b.core;

const TRANG_SHOP = "https://banhang.shopee.vn/portal/product/list/live/all?cnsc_shop_id=777";

// Rút ngắn mọi hạn để test chạy nhanh.
Object.assign(up.HAN_UPLOAD_SP, {
  choTrangTaiMs: 500,
  choTabDangLenMs: 500,
  choSauChonMinMs: 20,
  choSauChonMaxMs: 30,
  nhipKiemBangMs: 15,
  nhipSongMs: 200,
  choFileChooserMs: 80,
  choXuatHienBangMs: 150,
  choXuLyMotFileMs: 800,
  choLamMoiBangMs: 5000,
  choNutUploadMoMs: 150,
  nhipHuyMs: 10,
  nhipChoTrangMs: 10,
});

function datLai(url = TRANG_SHOP) {
  st.datLai();
  b.lay();
  st.them(5, url);
  ctx.shopTabId = 5;
}

const ketQua = () => b.goi.filter((g) => g.kind === "sellerAppKetQua");
const tienDo = () => b.goi.filter((g) => g.kind === "sellerAppTienDo" && !g.data.nhan);
const goiNhan = () => b.goi.filter((g) => g.kind === "sellerAppTienDo" && g.data.nhan === true);
const cho = (ms) => new Promise((r) => setTimeout(r, ms));

test("nguồn flow-upload-products.js & background.js: không gửi action error, nối đủ hai lệnh uploadProducts + uploadProductsStop", () => {
  const code = fs.readFileSync(path.join(GOC, "flow-upload-products.js"), "utf8")
    .split("\n").filter((l) => !l.trim().startsWith("//")).join("\n");
  assert.doesNotMatch(code, /action:\s*["']error["']/);
  const bg = fs.readFileSync(path.join(GOC, "background.js"), "utf8");
  assert.match(bg, /case "uploadProducts":\s+await doUploadProducts\(cmd\)/);
  assert.match(bg, /case "uploadProductsStop":\s+await doUploadProductsStop\(cmd\)/);
  assert.match(bg, /case "downloadMassTemplate":\s+await doDownloadMassTemplate\(cmd\)/);
  assert.match(bg, /case "downloadMassTemplateStop":\s+await doDownloadMassTemplateStop\(cmd\)/);
});

test("phanLoaiTrangThaiUpload: phân biệt đúng đang xử lý / thành công 1 phần / thất bại / thành công / spinner", () => {
  assert.equal(up.phanLoaiTrangThaiUpload("Đang xử lý"), "processing");
  assert.equal(up.phanLoaiTrangThaiUpload("Đang tải lên..."), "processing");
  assert.equal(up.phanLoaiTrangThaiUpload("Processing"), "processing");
  assert.equal(up.phanLoaiTrangThaiUpload("Thành công một phần"), "partial");
  assert.equal(up.phanLoaiTrangThaiUpload("Thành công 1 phần"), "partial");
  assert.equal(up.phanLoaiTrangThaiUpload("Partially Successful"), "partial");
  assert.equal(up.phanLoaiTrangThaiUpload("Thất bại"), "failed");
  assert.equal(up.phanLoaiTrangThaiUpload("Không thành công"), "failed");
  assert.equal(up.phanLoaiTrangThaiUpload("Failed"), "failed");
  assert.equal(up.phanLoaiTrangThaiUpload("Thành công"), "success");
  assert.equal(up.phanLoaiTrangThaiUpload("Success"), "success");
  assert.equal(up.phanLoaiTrangThaiUpload("", true), "processing");
  assert.equal(up.phanLoaiTrangThaiUpload("—", false), "unknown");
  assert.equal(up.laTrangThaiXong("success"), true);
  assert.equal(up.laTrangThaiXong("partial"), true);
  assert.equal(up.laTrangThaiXong("failed"), true);
  assert.equal(up.laTrangThaiXong("processing"), false);
  assert.equal(up.laLoiDaySlot("Tối đa 5 tập tin đang xử lý cùng lúc"), true);
  assert.equal(up.laLoiDaySlot("Kích thước file vượt quá 3.0 MB"), false);
});

test("khopDongMoiChoFile: không nhầm dòng lịch sử cũ trùng tên file khi dòng mới chưa lên bảng", () => {
  const cu = [
    { index: 0, dateText: "14/12/2026 10:00", fileName: "shop-a_1.xlsx", statusText: "Thành công", hasSpinner: false, sig: "14/12/2026 10:00|shop-a_1.xlsx" },
  ];
  const moc = up.chupMocFileTrongBang(cu, "shop-a_1.xlsx");
  assert.deepEqual(moc, { prevCount: 1, prevTopSig: "14/12/2026 10:00|shop-a_1.xlsx" });

  const item = { baseName: "shop-a_1.xlsx", ...moc, seenInTable: false, matchedSig: null };
  // Bảng vẫn chỉ có dòng hôm qua ⇒ chưa khớp
  assert.equal(up.khopDongMoiChoFile(cu, item), null);

  // Dòng mới vừa xuất hiện ở đầu bảng ⇒ khớp đúng dòng index 0
  const moi = [
    { index: 0, dateText: "15/12/2026 16:30", fileName: "shop-a_1.xlsx", statusText: "Đang xử lý", hasSpinner: true, sig: "15/12/2026 16:30|shop-a_1.xlsx" },
    { index: 1, dateText: "14/12/2026 10:00", fileName: "shop-a_1.xlsx", statusText: "Thành công", hasSpinner: false, sig: "14/12/2026 10:00|shop-a_1.xlsx" },
  ];
  const hit = up.khopDongMoiChoFile(moi, item);
  assert.ok(hit);
  assert.equal(hit.index, 0);
  assert.equal(up.phanLoaiTrangThaiUpload(hit.row.statusText, hit.row.hasSpinner), "processing");
});

/** Lắp kịch bản trang Đăng Hàng Loạt giả + CDP mock (hỗ trợ cả fileChooser intercept lẫn direct objectId). */
function lapKichBanUpload({
  banDau = [],
  dungFileChooser = true,
  khiChonFile,
  khiDocBang,
  nutKhoa = false,
} = {}) {
  let tabDangLenActive = false;
  const rows = [...banDau];
  const daChon = [];
  const debuggerListeners = new Set();
  let interceptEnabled = false;
  let seq = 0;

  chrome.debugger.onEvent = {
    addListener(fn) { debuggerListeners.add(fn); },
    removeListener(fn) { debuggerListeners.delete(fn); },
  };
  chrome.debugger.sendCommand = (target, method, params, cb) => {
    if (method === "Page.setInterceptFileChooserDialog") {
      interceptEnabled = Boolean(params && params.enabled);
      cb && cb({});
      return;
    }
    if (method === "Input.dispatchMouseEvent") {
      if (params.type === "mouseReleased" && interceptEnabled && dungFileChooser) {
        setTimeout(() => {
          for (const fn of [...debuggerListeners]) {
            fn({ tabId: target.tabId }, "Page.fileChooserOpened", { backendNodeId: 9001, mode: "selectSingle" });
          }
        }, 5);
      }
      cb && cb({});
      return;
    }
    if (method === "Runtime.evaluate") {
      cb && cb({ result: { objectId: "obj-input-1" } });
      return;
    }
    if (method === "DOM.setFileInputFiles") {
      const f = params.files[0];
      const base = up.tenFileTuDuongDan(f);
      daChon.push({ file: f, base, at: Date.now(), via: params.backendNodeId ? "fileChooser" : "objectId" });
      if (khiChonFile) {
        khiChonFile(f, base, rows, ++seq);
      } else {
        rows.unshift({
          index: 0,
          dateText: `15/12/2026 16:${String(seq).padStart(2, "0")}`,
          fileName: base,
          statusText: "Đang xử lý",
          hasSpinner: true,
          sig: `15/12/2026 16:${String(seq).padStart(2, "0")}|${base}`,
        });
      }
      cb && cb({});
      return;
    }
    cb && cb({});
  };

  chrome.scripting.executeScript = async ({ target, func }) => {
    assert.equal(target.tabId, 5);
    if (func === up.pageBamTabDangLen) {
      const wasActive = tabDangLenActive;
      tabDangLenActive = true;
      return [{ result: { found: true, active: true, clicked: !wasActive, rect: { left: 120, top: 10, width: 80, height: 32 } } }];
    }
    if (func === up.pageChuanBiChonFile) {
      return [{ result: { hasInput: tabDangLenActive, disabled: nutKhoa, btnRect: { left: 200, top: 200, width: 120, height: 36 } } }];
    }
    if (func === up.pageDocBangUpload) {
      if (khiDocBang) khiDocBang(rows, daChon);
      const indexed = rows.map((r, i) => ({ ...r, index: i }));
      return [{ result: { hasInput: tabDangLenActive, uploadTabActive: tabDangLenActive, uploadDisabled: nutKhoa, uploadingInDragger: false, errorToast: null, rows: indexed } }];
    }
    throw new Error("Hàm executeScript lạ: " + func?.name);
  };

  return { rows, daChon };
}

test("luồng đủ 7 file: không bao giờ vượt quá 5 file đang xử lý cùng lúc, chờ tất cả 7 file xong mới kết thúc (cả Thành công + Thành công 1 phần)", async () => {
  datLai();
  let maxDangXuLyThay = 0;
  let soLanDoc = 0;
  const { daChon } = lapKichBanUpload({
    dungFileChooser: true,
    khiChonFile(f, base, rows, seq) {
      const dang = rows.filter((r) => up.phanLoaiTrangThaiUpload(r.statusText, r.hasSpinner) === "processing").length;
      assert.ok(dang < 5, `chọn ${base} khi đã có ${dang} file đang xử lý (phải < 5)`);
      rows.unshift({
        dateText: `t${seq}`,
        fileName: base,
        statusText: "Đang xử lý",
        hasSpinner: true,
        sig: `t${seq}|${base}`,
      });
      const sau = rows.filter((r) => up.phanLoaiTrangThaiUpload(r.statusText, r.hasSpinner) === "processing").length;
      if (sau > maxDangXuLyThay) maxDangXuLyThay = sau;
    },
    khiDocBang(rows) {
      soLanDoc++;
      // Khi đạt 5 file đang xử lý (hoặc đã chọn hết 7 file), mỗi 2 nhịp đọc thì 1 file lâu nhất xong.
      const dang = rows.filter((r) => up.phanLoaiTrangThaiUpload(r.statusText, r.hasSpinner) === "processing");
      if ((dang.length >= 5 || daChon.length === 7) && dang.length > 0 && soLanDoc % 2 === 0) {
        const cuNhat = dang[dang.length - 1];
        cuNhat.statusText = cuNhat.fileName.endsWith("_3.xlsx") ? "Thành công 1 phần" : "Thành công";
        cuNhat.hasSpinner = false;
      }
    },
  });

  const files = Array.from({ length: 7 }, (_, i) => `D:\\export-shopee-xlsx\\shop-a_AoNu_20261215_${i + 1}.xlsx`);
  await up.doUploadProducts({ token: "up-7", files });

  assert.equal(st.tabs[5].url, up.URL_DANG_HANG_LOAT);
  assert.deepEqual(daChon.map((x) => x.base), files.map((f) => up.tenFileTuDuongDan(f)));
  assert.ok(daChon.every((x) => x.via === "fileChooser"));
  assert.equal(maxDangXuLyThay, 5, "phải chạy tối đa 5 file cùng lúc");
  assert.equal(goiNhan().length, 1);

  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.viec, "uploadProducts");
  assert.equal(kq[0].data.canhBao, "mot-phan");
  assert.match(kq[0].data.tomTat, /7\/7 file/);
  assert.match(kq[0].data.tomTat, /6 thành công/);
  assert.match(kq[0].data.tomTat, /1 thành công 1 phần/);
  assert.ok(!b.goi.some((g) => g.action === "error"));
});

test("dự phòng direct input (khi không có fileChooserOpened) + file thất bại trên Shopee ⇒ ok:false, vẫn chạy hết các file còn lại", async () => {
  datLai();
  const { daChon } = lapKichBanUpload({
    dungFileChooser: false,
    khiChonFile(f, base, rows, seq) {
      rows.unshift({
        dateText: `d${seq}`,
        fileName: base,
        statusText: base.endsWith("_2.xlsx") ? "Thất bại" : "Thành công",
        hasSpinner: false,
        sig: `d${seq}|${base}`,
      });
    },
  });

  const files = ["D:\\ex\\s_1.xlsx", "D:\\ex\\s_2.xlsx", "D:\\ex\\s_3.xlsx"];
  await up.doUploadProducts({ token: "up-fail", files });

  assert.equal(daChon.length, 3);
  assert.ok(daChon.every((x) => x.via === "objectId"));
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, false);
  assert.match(kq[0].data.tomTat, /2 thành công, 1 thất bại/);
  assert.match(kq[0].data.tomTat, /s_2\.xlsx/);
});

test("sẵn có 5 file đang xử lý trên trang trước khi bắt đầu ⇒ phải chờ có slot trống mới chọn file 1", async () => {
  datLai();
  const banDau = Array.from({ length: 5 }, (_, i) => ({
    dateText: `old${i}`,
    fileName: `cu_${i + 1}.xlsx`,
    statusText: "Đang xử lý",
    hasSpinner: true,
    sig: `old${i}|cu_${i + 1}.xlsx`,
  }));
  let nhip = 0;
  const { daChon } = lapKichBanUpload({
    banDau,
    khiDocBang(rows) {
      nhip++;
      if (nhip === 3) {
        // Giải phóng 1 file cũ sau 3 nhịp chờ
        rows[rows.length - 1].statusText = "Thành công";
        rows[rows.length - 1].hasSpinner = false;
      }
      // File mới chọn xong ở nhịp sau
      for (const r of rows) {
        if (r.fileName === "moi_1.xlsx") { r.statusText = "Thành công"; r.hasSpinner = false; }
      }
    },
  });

  await up.doUploadProducts({ token: "up-pre5", files: ["D:\\ex\\moi_1.xlsx"] });
  assert.ok(nhip >= 3, "phải chờ ít nhất tới khi 1 file cũ xong");
  assert.equal(daChon.length, 1);
  assert.equal(ketQua()[0].data.ok, true);
});

test("uploadProductsStop dừng giữa chừng và KHÔNG gửi gói kết quả; tab rơi captcha ⇒ loai captcha", async () => {
  datLai();
  lapKichBanUpload({
    khiDocBang() { /* giữ mãi Đang xử lý */ },
  });
  const p = up.doUploadProducts({ token: "up-stop", files: ["D:\\ex\\a_1.xlsx", "D:\\ex\\a_2.xlsx"] });
  await cho(60);
  await up.doUploadProductsStop({ token: "up-stop" });
  await p;
  assert.equal(ketQua().length, 0);

  datLai("https://banhang.shopee.vn/verify/traffic");
  await up.doUploadProducts({ token: "up-cap", files: ["D:\\ex\\a_1.xlsx"] });
  assert.equal(ketQua().length, 1);
  assert.equal(ketQua()[0].data.ok, false);
  assert.equal(ketQua()[0].data.loai, "captcha");
});

test("pageDocBangUpload: wrapper bọc nhiều dòng không nuốt dòng con; tên file chứa 'thanh-cong' không đánh lừa trạng thái", () => {
  const prevDoc = globalThis.document;
  try {
    const mkCell = (text) => ({ textContent: text });
    const row1 = {
      textContent: "15/12/2026 16:30 shop-thanh-cong_1.xlsx 0/50 Đang xử lý",
      contains: () => false,
      querySelectorAll: () => [mkCell("15/12/2026 16:30"), mkCell("shop-thanh-cong_1.xlsx"), mkCell("0/50"), mkCell("Đang xử lý")],
      querySelector: (s) => (s.includes("loading") ? {} : null),
    };
    const row2 = {
      textContent: "15/12/2026 16:29 shop-thanh-cong_2.xlsx 50/50 Thành công một phần",
      contains: () => false,
      querySelectorAll: () => [mkCell("15/12/2026 16:29"), mkCell("shop-thanh-cong_2.xlsx"), mkCell("50/50"), mkCell("Thành công một phần")],
      querySelector: () => null,
    };
    const wrapper = {
      textContent: row1.textContent + " " + row2.textContent,
      contains: (o) => o === row1 || o === row2,
      querySelectorAll: () => [],
      querySelector: () => null,
    };
    const activeTab = { textContent: "Đăng lên", classList: { contains: (c) => c === "active" }, getAttribute: () => null };
    const uploadRoot = { classList: { contains: () => false }, querySelector: () => null };
    const fileInput = { disabled: false, closest: () => uploadRoot };

    globalThis.document = {
      querySelector: (sel) => (sel.includes("input") ? fileInput : null),
      querySelectorAll: (sel) => {
        if (sel.includes("eds-tabs__nav-tab")) return [activeTab];
        if (sel.includes("eds-table")) return [wrapper, row1, row2];
        return [];
      },
    };

    const snap = up.pageDocBangUpload();
    assert.equal(snap.hasInput, true);
    assert.equal(snap.uploadTabActive, true);
    assert.equal(snap.rows.length, 2, "wrapper không được nuốt 2 dòng thật bên trong");
    assert.equal(snap.rows[0].fileName, "shop-thanh-cong_1.xlsx");
    assert.equal(up.phanLoaiTrangThaiUpload(snap.rows[0].statusText, snap.rows[0].hasSpinner), "processing");
    assert.equal(snap.rows[1].fileName, "shop-thanh-cong_2.xlsx");
    assert.equal(up.phanLoaiTrangThaiUpload(snap.rows[1].statusText, snap.rows[1].hasSpinner), "partial");
  } finally {
    globalThis.document = prevDoc;
  }
});

test("doDownloadMassTemplate: mở /import/download → chọn Bản mẫu nâng cao → chọn danh mục cấp 1 → bấm Tải về → trả filePath", async () => {
  datLai();
  Object.assign(up.HAN_UPLOAD_SP, { choDanhMucMs: 500, choTaiBanMauMs: 600, choRetryClickTaiVeMs: 200 });

  let radioChecked = false;
  let selectedCat = "";
  const dbgListeners = new Set();
  const cdpCalls = [];

  chrome.debugger.onEvent = {
    addListener(fn) { dbgListeners.add(fn); },
    removeListener(fn) { dbgListeners.delete(fn); },
  };
  chrome.debugger.sendCommand = (target, method, params, cb) => {
    cdpCalls.push({ method, params });
    cb && cb({});
  };
  chrome.scripting.executeScript = async ({ func, args = [] }) => {
    if (func === up.pageChonBanMauNangCao) {
      radioChecked = true;
      return [{ result: { found: true, checked: true, clicked: true, rect: { left: 10, top: 20, width: 100, height: 24 } } }];
    }
    if (func === up.pageChonDanhMucCap1) {
      assert.equal(radioChecked, true);
      selectedCat = args[0];
      return [{ result: { listReady: true, found: true, selected: true, prohibited: false, matchedText: args[0], count: 27, rect: { left: 10, top: 60, width: 120, height: 28 } } }];
    }
    if (func === up.pageBamTaiVeBanMau) {
      setTimeout(() => {
        for (const fn of [...dbgListeners]) {
          fn({ tabId: 5 }, "Browser.downloadWillBegin", { guid: "g-1", suggestedFilename: "Shopee_mass_upload_100017.xlsx" });
          fn({ tabId: 5 }, "Browser.downloadProgress", { guid: "g-1", state: "completed" });
        }
      }, 15);
      return [{ result: { found: true, disabled: false, loading: false, clicked: true, rect: { left: 10, top: 200, width: 80, height: 32 }, errorToast: null } }];
    }
    throw new Error("Hàm executeScript lạ: " + func?.name);
  };

  await up.doDownloadMassTemplate({ token: "dl-1", categoryName: "Thời Trang Nữ", downloadDir: "D:\\tmp\\tpl" });

  assert.equal(st.tabs[5].url, up.URL_TAI_BAN_MAU);
  assert.equal(selectedCat, "Thời Trang Nữ");
  assert.ok(cdpCalls.some((c) => c.method === "Browser.setDownloadBehavior" && c.params.downloadPath === "D:\\tmp\\tpl"));
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.viec, "downloadMassTemplate");
  assert.equal(kq[0].data.filePath, "D:\\tmp\\tpl\\Shopee_mass_upload_100017.xlsx");
  assert.ok(!b.goi.some((g) => g.action === "error"));
});

test("doDownloadMassTemplate: đặt thư mục tải trên target browser, sự kiện không có tabId vẫn ra filePath", async () => {
  datLai();
  Object.assign(up.HAN_UPLOAD_SP, { choDanhMucMs: 500, choTaiBanMauMs: 600, choRetryClickTaiVeMs: 200 });

  const dbgListeners = new Set();
  const cdpCalls = [];
  const attaches = [];
  chrome.debugger.onEvent = {
    addListener(fn) { dbgListeners.add(fn); },
    removeListener(fn) { dbgListeners.delete(fn); },
  };
  chrome.debugger.getTargets = (cb) => {
    const list = [{ type: "browser", id: "br-1", attached: false }, { type: "page", id: "pg", tabId: 5, attached: true }];
    if (cb) cb(list);
    return Promise.resolve(list);
  };
  chrome.debugger.attach = (t, _v, cb) => {
    attaches.push(t);
    chrome.runtime.lastError = null;
    cb && cb();
  };
  chrome.debugger.sendCommand = (target, method, params, cb) => {
    cdpCalls.push({ target, method, params });
    cb && cb({});
  };
  chrome.scripting.executeScript = async ({ func, args = [] }) => {
    if (func === up.pageChonBanMauNangCao) {
      return [{ result: { found: true, checked: true, clicked: true, rect: { left: 10, top: 20, width: 100, height: 24 } } }];
    }
    if (func === up.pageChonDanhMucCap1) {
      return [{ result: { listReady: true, found: true, selected: true, prohibited: false, matchedText: args[0], count: 27, rect: null } }];
    }
    if (func === up.pageBamTaiVeBanMau) {
      setTimeout(() => {
        for (const fn of [...dbgListeners]) {
          fn({ targetId: "br-1" }, "Browser.downloadWillBegin", { guid: "g-2", suggestedFilename: "mau-thoi-trang-nu.xlsx" });
          fn({ targetId: "br-1" }, "Browser.downloadProgress", { guid: "g-2", state: "completed" });
        }
      }, 15);
      return [{ result: { found: true, disabled: false, loading: false, clicked: true, rect: { left: 10, top: 200, width: 80, height: 32 }, errorToast: null } }];
    }
    throw new Error("Hàm executeScript lạ: " + func?.name);
  };

  await up.doDownloadMassTemplate({ token: "dl-browser", categoryName: "Thời Trang Nữ", downloadDir: "D:\\tmp\\tpl\\" });

  assert.ok(attaches.some((t) => t.targetId === "br-1"));
  const dat = cdpCalls.find((c) => c.method === "Browser.setDownloadBehavior" && c.params.behavior === "allow");
  assert.ok(dat);
  assert.equal(dat.target.targetId, "br-1");
  assert.equal(dat.params.downloadPath, "D:\\tmp\\tpl");
  const nha = cdpCalls.find((c) => c.method === "Browser.setDownloadBehavior" && c.params.behavior === "default");
  assert.ok(nha);
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.filePath, "D:\\tmp\\tpl\\mau-thoi-trang-nu.xlsx");
});

test("doDownloadMassTemplate: bắt blob trong trang thì trả fileBase64, không cần hộp Save", async () => {
  datLai();
  Object.assign(up.HAN_UPLOAD_SP, { choDanhMucMs: 500, choTaiBanMauMs: 600, choRetryClickTaiVeMs: 5_000 });
  chrome.debugger.onEvent = { addListener() {}, removeListener() {} };
  chrome.debugger.sendCommand = (_t, _m, _p, cb) => cb && cb({});
  const b64 = Buffer.from("PK-mau").toString("base64");
  chrome.scripting.executeScript = async ({ func }) => {
    if (func === up.pageChonBanMauNangCao) return [{ result: { found: true, checked: true, clicked: true, rect: null } }];
    if (func === up.pageChonDanhMucCap1) return [{ result: { listReady: true, found: true, selected: true, prohibited: false, matchedText: "Giày Dép Nữ", count: 27, rect: null } }];
    if (func === up.pageGanBatTaiXlsx) return [{ result: { installed: true } }];
    if (func === up.pageBamTaiVeBanMau) return [{ result: { found: true, disabled: false, loading: false, clicked: true, rect: null, errorToast: null } }];
    if (func === up.pageLayXlsxDaBat) return [{ result: { name: "Shopee_mass_upload.xlsx", b64 } }];
    return [{ result: null }];
  };
  await up.doDownloadMassTemplate({ token: "dl-blob", categoryName: "Giày Dép Nữ", downloadDir: "D:\\tmp\\tpl" });
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, true);
  assert.equal(kq[0].data.fileBase64, b64);
  assert.equal(kq[0].data.fileName, "Shopee_mass_upload.xlsx");
});

test("doDownloadMassTemplate: danh mục Không hỗ trợ ⇒ ok:false với thông báo rõ ràng", async () => {
  datLai();
  chrome.debugger.onEvent = { addListener() {}, removeListener() {} };
  chrome.debugger.sendCommand = (_t, _m, _p, cb) => cb && cb({});
  chrome.scripting.executeScript = async ({ func }) => {
    if (func === up.pageChonBanMauNangCao) return [{ result: { found: true, checked: true, clicked: true, rect: null } }];
    if (func === up.pageChonDanhMucCap1) return [{ result: { listReady: true, found: true, selected: false, prohibited: true, matchedText: "Ô tô", count: 31, rect: null } }];
    return [{ result: null }];
  };
  await up.doDownloadMassTemplate({ token: "dl-prohib", categoryName: "Ô tô", downloadDir: "D:\\tmp\\tpl" });
  const kq = ketQua();
  assert.equal(kq.length, 1);
  assert.equal(kq[0].data.ok, false);
  assert.match(kq[0].data.tomTat, /Không hỗ trợ/);
});

test("bat-tai-xlsx: showSaveFilePicker của file xlsx không gọi hộp gốc, close() ra base64", async () => {
  let goiGoc = 0;
  const window = {
    showSaveFilePicker: () => { goiGoc++; return Promise.reject(new Error("dialog")); },
  };
  const sandbox = {
    window,
    Window: function Window() {},
    URL: { revokeObjectURL() {} },
    HTMLAnchorElement: { prototype: { click() {} } },
    EventTarget: { prototype: { dispatchEvent() { return true; } } },
    Uint8Array,
    ArrayBuffer,
    Array,
    Blob,
    btoa,
    Promise,
    String,
    Object,
    TextEncoder,
    fetch,
  };
  sandbox.Window.prototype = {};
  sandbox.globalThis = sandbox;
  vm.runInNewContext(fs.readFileSync(path.join(GOC, "bat-tai-xlsx.js"), "utf8"), sandbox);
  const handle = await window.showSaveFilePicker({
    suggestedName: "Shopee_mass_upload.xlsx",
    types: [{ description: "Microsoft Excel Worksheet", accept: { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": [".xlsx"] } }],
  });
  assert.equal(goiGoc, 0);
  const w = await handle.createWritable();
  await w.write(Uint8Array.from([80, 75, 3, 4]));
  await w.close();
  assert.equal(window.__pmXlsx.name, "Shopee_mass_upload.xlsx");
  assert.equal(Buffer.from(window.__pmXlsx.b64, "base64").toString("latin1"), "PK\u0003\u0004");

  await window.showSaveFilePicker({ suggestedName: "anh.png" }).catch(() => {});
  assert.equal(goiGoc, 1);
});

test("choLamMoiBangMs: chờ trang reload xong (hết status loading & mất reloadMarker cũ) mới đọc bảng mới / chọn file 6", async () => {
  datLai();
  const savedHan = { ...up.HAN_UPLOAD_SP };
  const savedReload = chrome.tabs.reload;
  const savedGet = chrome.tabs.get;
  Object.assign(up.HAN_UPLOAD_SP, {
    choTrangTaiMs: 800,
    choTabDangLenMs: 800,
    choSauChonMinMs: 10,
    choSauChonMaxMs: 15,
    nhipKiemBangMs: 10,
    choLamMoiBangMs: 80,
    nhipChoTrangMs: 10,
  });

  try {
    const rows = [];
    const daChon = [];
    const markerCalls = [];
    let tabDangLenActive = false;
    let currentMarker = null;
    let markerAtReload = null;
    let reloadCount = 0;
    let inReloadTransition = false;
    let loadingGetCalls = 0;
    let docCalledWhileLoading = 0;
    let staleDomReads = 0;
    let bamDuringReload = 0;
    let setFileDuringReload = 0;
    let daChonAtReloadEnd = null;
    let seq = 0;
    const dbgListeners = new Set();

    chrome.debugger.onEvent = {
      addListener(fn) { dbgListeners.add(fn); },
      removeListener(fn) { dbgListeners.delete(fn); },
    };
    chrome.debugger.sendCommand = (target, method, params, cb) => {
      if (method === "Runtime.evaluate") {
        cb && cb({ result: { objectId: "obj-input-reload" } });
        return;
      }
      if (method === "DOM.setFileInputFiles") {
        if (inReloadTransition || st.tabs[5].status === "loading" || currentMarker !== null) {
          setFileDuringReload++;
        }
        const f = params.files[0];
        const base = up.tenFileTuDuongDan(f);
        daChon.push({ file: f, base, at: Date.now() });
        seq++;
        rows.unshift({
          index: 0,
          dateText: `r${seq}`,
          fileName: base,
          statusText: "Đang xử lý",
          hasSpinner: true,
          sig: `r${seq}|${base}`,
        });
        cb && cb({});
        return;
      }
      cb && cb({});
    };

    chrome.tabs.get = async (id) => {
      const t = await savedGet(id);
      if (id === 5 && inReloadTransition && t.status === "loading") {
        loadingGetCalls++;
        // Giữ status="loading" qua 2 nhịp lặp (mỗi nhịp gọi kiemTab + tabHienTai)
        if (loadingGetCalls >= 4) {
          t.status = "complete";
        }
      }
      return t;
    };

    chrome.tabs.reload = async (id) => {
      assert.equal(id, 5);
      assert.ok(currentMarker, "phải gắn reloadMarker trước khi gọi chrome.tabs.reload");
      reloadCount++;
      markerAtReload = currentMarker;
      inReloadTransition = true;
      loadingGetCalls = 0;
      st.tabs[5].status = "loading";
    };

    chrome.scripting.executeScript = async ({ target, func, args = [] }) => {
      assert.equal(target.tabId, 5);
      if (func === up.pageDatMocTruocReload) {
        currentMarker = args[0];
        markerCalls.push(currentMarker);
        return [{ result: true }];
      }
      if (func === up.pageBamTabDangLen) {
        if (inReloadTransition) bamDuringReload++;
        const wasActive = tabDangLenActive;
        tabDangLenActive = true;
        return [{ result: { found: true, active: true, clicked: !wasActive, rect: { left: 120, top: 10, width: 80, height: 32 } } }];
      }
      if (func === up.pageChuanBiChonFile) {
        return [{ result: { hasInput: tabDangLenActive, disabled: false, btnRect: null } }];
      }
      if (func === up.pageDocBangUpload) {
        if (st.tabs[5].status === "loading") {
          docCalledWhileLoading++;
        }
        if (inReloadTransition && st.tabs[5].status === "complete") {
          if (staleDomReads < 2) {
            staleDomReads++;
            // Giả lập DOM cũ chưa unload (vẫn còn nguyên reloadMarker)
            return [{ result: { hasInput: true, uploadTabActive: true, uploadDisabled: false, uploadingInDragger: false, errorToast: null, reloadMarker: markerAtReload, rows: rows.map((r, i) => ({ ...r, index: i })) } }];
          }
          // DOM mới đã nạp xong: xoá marker và giải phóng 1 slot để chọn file 6
          currentMarker = null;
          inReloadTransition = false;
          daChonAtReloadEnd = daChon.length;
          const cuNhat = rows[rows.length - 1];
          if (cuNhat) {
            cuNhat.statusText = "Thành công";
            cuNhat.hasSpinner = false;
          }
        }
        // Khi file 6 đã được chọn và vào bảng, cho các file còn lại hoàn tất
        if (daChon.length === 6) {
          for (const r of rows) {
            r.statusText = "Thành công";
            r.hasSpinner = false;
          }
        }
        return [{ result: { hasInput: tabDangLenActive, uploadTabActive: tabDangLenActive, uploadDisabled: false, uploadingInDragger: false, errorToast: null, reloadMarker: currentMarker, rows: rows.map((r, i) => ({ ...r, index: i })) } }];
      }
      throw new Error("Hàm executeScript lạ: " + func?.name);
    };

    const files = Array.from({ length: 6 }, (_, i) => `D:\\ex\\rl_${i + 1}.xlsx`);
    await up.doUploadProducts({ token: "up-reload", files });

    assert.ok(markerCalls.length >= 1, "phải gọi pageDatMocTruocReload khi làm mới bảng");
    assert.ok(reloadCount >= 1, "phải gọi chrome.tabs.reload khi bảng đứng yên quá choLamMoiBangMs");
    assert.equal(docCalledWhileLoading, 0, "không được đọc DOM khi tab.status === 'loading'");
    assert.ok(staleDomReads >= 2, "phải gặp và bỏ qua DOM cũ còn reloadMarker");
    assert.equal(bamDuringReload, 0, "không được bấm tab Đăng lên trên DOM cũ đang chờ unload");
    assert.equal(setFileDuringReload, 0, "tuyệt đối không gọi DOM.setFileInputFiles lúc trang đang reload");
    assert.equal(daChonAtReloadEnd, 5, "file 6 chỉ được chọn sau khi DOM mới nạp xong");
    assert.deepEqual(daChon.map((x) => x.base), files.map((f) => up.tenFileTuDuongDan(f)));
    assert.equal(ketQua().length, 1);
    assert.equal(ketQua()[0].data.ok, true);
    assert.match(ketQua()[0].data.tomTat, /6\/6 file/);
  } finally {
    Object.assign(up.HAN_UPLOAD_SP, savedHan);
    chrome.tabs.reload = savedReload;
    chrome.tabs.get = savedGet;
  }
});

test("pageGanBatTaiXlsx reset window.__pmXlsx cũ kể cả khi bat-tai-xlsx.js đã nạp; pageLayXlsxDaBat chỉ đọc 1 lần", () => {
  const prevBat = window.__pmBatXlsx;
  const prevXlsx = window.__pmXlsx;
  const prevDang = window.__pmXlsxDang;
  try {
    window.__pmBatXlsx = true;
    window.__pmXlsxDang = true;
    window.__pmXlsx = { name: "cu.xlsx", b64: "AAAA" };

    const kq = up.pageGanBatTaiXlsx();
    assert.deepEqual(kq, { installed: true });
    assert.equal(window.__pmXlsx, null);
    assert.equal(window.__pmXlsxDang, false);
    assert.equal(up.pageLayXlsxDaBat(), null);

    // Đọc thành công 1 lần thì xoá luôn
    window.__pmXlsx = { name: "moi.xlsx", b64: "BBBB" };
    assert.deepEqual(up.pageLayXlsxDaBat(), { name: "moi.xlsx", b64: "BBBB", error: "" });
    assert.equal(window.__pmXlsx, null);
    assert.equal(up.pageLayXlsxDaBat(), null);

    // Đọc lỗi 1 lần thì xoá luôn
    window.__pmXlsx = { error: "Failed to fetch blob" };
    assert.deepEqual(up.pageLayXlsxDaBat(), { name: "", b64: "", error: "Failed to fetch blob" });
    assert.equal(window.__pmXlsx, null);
    assert.equal(up.pageLayXlsxDaBat(), null);
  } finally {
    if (prevBat === undefined) delete window.__pmBatXlsx; else window.__pmBatXlsx = prevBat;
    if (prevXlsx === undefined) delete window.__pmXlsx; else window.__pmXlsx = prevXlsx;
    if (prevDang === undefined) delete window.__pmXlsxDang; else window.__pmXlsxDang = prevDang;
  }
});

test("doDownloadMassTemplate: gặp doc.error thì chốt thất bại ngay lập tức, không treo chờ choTaiBanMauMs", async () => {
  datLai();
  const savedHan = { ...up.HAN_UPLOAD_SP };
  Object.assign(up.HAN_UPLOAD_SP, { choDanhMucMs: 500, choTaiBanMauMs: 5000, choRetryClickTaiVeMs: 5000 });
  try {
    chrome.debugger.onEvent = { addListener() {}, removeListener() {} };
    chrome.debugger.sendCommand = (_t, _m, _p, cb) => cb && cb({});
    let tClick = 0;
    chrome.scripting.executeScript = async ({ func }) => {
      if (func === up.pageChonBanMauNangCao) return [{ result: { found: true, checked: true, clicked: true, rect: null } }];
      if (func === up.pageChonDanhMucCap1) return [{ result: { listReady: true, found: true, selected: true, prohibited: false, matchedText: "Giày Dép Nữ", count: 27, rect: null } }];
      if (func === up.pageGanBatTaiXlsx) return [{ result: { installed: true } }];
      if (func === up.pageBamTaiVeBanMau) {
        tClick = Date.now();
        return [{ result: { found: true, disabled: false, loading: false, clicked: true, rect: null, errorToast: null } }];
      }
      if (func === up.pageLayXlsxDaBat) return [{ result: { name: "", b64: "", error: "Failed to fetch blob" } }];
      return [{ result: null }];
    };

    const t0 = Date.now();
    await up.doDownloadMassTemplate({ token: "dl-err", categoryName: "Giày Dép Nữ", downloadDir: "D:\\tmp\\tpl" });
    const totalMs = Date.now() - t0;
    const afterClickMs = Date.now() - tClick;

    assert.ok(tClick > 0);
    assert.ok(afterClickMs < 500, `phải chốt lỗi ngay sau khi thấy doc.error, thực tế sau khi bấm: ${afterClickMs}ms`);
    assert.ok(totalMs < 2000, `không được treo chờ choTaiBanMauMs (5000ms), thực tế: ${totalMs}ms`);
    const kq = ketQua();
    assert.equal(kq.length, 1);
    assert.equal(kq[0].data.ok, false);
    assert.equal(kq[0].data.loai, "other");
    assert.match(kq[0].data.tomTat, /Không đọc được file bản mẫu tải về/);
    assert.match(kq[0].data.tomTat, /Failed to fetch blob/);
  } finally {
    Object.assign(up.HAN_UPLOAD_SP, savedHan);
  }
});

test("choLamMoiBangMs: pageDatMocTruocReload trả null + nhịp đầu sau reload còn status complete thì vẫn chờ qua pha loading rồi mới chọn file 6", async () => {
  datLai();
  const savedHan = { ...up.HAN_UPLOAD_SP };
  const savedReload = chrome.tabs.reload;
  const savedGet = chrome.tabs.get;
  Object.assign(up.HAN_UPLOAD_SP, {
    choTrangTaiMs: 800,
    choTabDangLenMs: 800,
    choSauChonMinMs: 10,
    choSauChonMaxMs: 15,
    nhipKiemBangMs: 10,
    choLamMoiBangMs: 80,
    nhipChoTrangMs: 10,
  });

  try {
    const rows = [];
    const daChon = [];
    let tabDangLenActive = false;
    let markerAttempts = 0;
    let reloadCount = 0;
    let inReloadTransition = false;
    let reloadPhase = "idle"; // "idle" | "pre-loading" | "loading" | "done"
    let preLoadingDocReads = 0;
    let loadingGetCalls = 0;
    let sawLoadingAfterPre = false;
    let bamDuringReload = 0;
    let setFileDuringReload = 0;
    let daChonAtReloadEnd = null;
    let seq = 0;

    chrome.debugger.onEvent = { addListener() {}, removeListener() {} };
    chrome.debugger.sendCommand = (_target, method, params, cb) => {
      if (method === "Runtime.evaluate") {
        cb && cb({ result: { objectId: "obj-input-nomoc" } });
        return;
      }
      if (method === "DOM.setFileInputFiles") {
        if (inReloadTransition || st.tabs[5].status === "loading") {
          setFileDuringReload++;
        }
        const f = params.files[0];
        const base = up.tenFileTuDuongDan(f);
        daChon.push({ file: f, base, at: Date.now() });
        seq++;
        rows.unshift({
          index: 0,
          dateText: `nm${seq}`,
          fileName: base,
          statusText: "Đang xử lý",
          hasSpinner: true,
          sig: `nm${seq}|${base}`,
        });
        cb && cb({});
        return;
      }
      cb && cb({});
    };

    chrome.tabs.get = async (id) => {
      const t = await savedGet(id);
      if (id === 5 && reloadPhase === "loading" && t.status === "loading") {
        sawLoadingAfterPre = true;
        loadingGetCalls++;
        if (loadingGetCalls >= 4) {
          t.status = "complete";
          reloadPhase = "done";
          inReloadTransition = false;
          daChonAtReloadEnd = daChon.length;
          const cuNhat = rows[rows.length - 1];
          if (cuNhat) {
            cuNhat.statusText = "Thành công";
            cuNhat.hasSpinner = false;
          }
        }
      }
      return t;
    };

    chrome.tabs.reload = async (id) => {
      assert.equal(id, 5);
      reloadCount++;
      inReloadTransition = true;
      reloadPhase = "pre-loading";
      loadingGetCalls = 0;
      // Giả lập ngay sau reload trình duyệt chưa kịp đổi status sang "loading"
      st.tabs[5].status = "complete";
    };

    chrome.scripting.executeScript = async ({ target, func }) => {
      assert.equal(target.tabId, 5);
      if (func === up.pageDatMocTruocReload) {
        markerAttempts++;
        // Mô phỏng chèn script thất bại (execTrang bắt lỗi và trả null)
        throw new Error("cannot inject marker");
      }
      if (func === up.pageBamTabDangLen) {
        if (inReloadTransition) bamDuringReload++;
        const wasActive = tabDangLenActive;
        tabDangLenActive = true;
        return [{ result: { found: true, active: true, clicked: !wasActive, rect: { left: 120, top: 10, width: 80, height: 32 } } }];
      }
      if (func === up.pageChuanBiChonFile) {
        return [{ result: { hasInput: tabDangLenActive, disabled: false, btnRect: null } }];
      }
      if (func === up.pageDocBangUpload) {
        if (reloadPhase === "pre-loading") {
          preLoadingDocReads++;
          // Trả DOM cũ còn hasInput & uploadTabActive, reloadMarker: null, rồi nhịp kế mới sang "loading"
          reloadPhase = "loading";
          st.tabs[5].status = "loading";
          return [{ result: { hasInput: true, uploadTabActive: true, uploadDisabled: false, uploadingInDragger: false, errorToast: null, reloadMarker: null, rows: rows.map((r, i) => ({ ...r, index: i })) } }];
        }
        if (daChon.length === 6) {
          for (const r of rows) {
            r.statusText = "Thành công";
            r.hasSpinner = false;
          }
        }
        return [{ result: { hasInput: tabDangLenActive, uploadTabActive: tabDangLenActive, uploadDisabled: false, uploadingInDragger: false, errorToast: null, reloadMarker: null, rows: rows.map((r, i) => ({ ...r, index: i })) } }];
      }
      throw new Error("Hàm executeScript lạ: " + func?.name);
    };

    const files = Array.from({ length: 6 }, (_, i) => `D:\\ex\\nm_${i + 1}.xlsx`);
    await up.doUploadProducts({ token: "up-reload-nomoc", files });

    assert.ok(markerAttempts >= 1, "phải thử đặt reloadMarker trước khi reload");
    assert.ok(reloadCount >= 1, "phải gọi chrome.tabs.reload");
    assert.ok(preLoadingDocReads >= 1, "test phải chạm đúng DOM cũ ở nhịp đầu status complete");
    assert.equal(sawLoadingAfterPre, true, "phải chờ tới khi tab đi qua pha loading");
    assert.equal(bamDuringReload, 0, "không được bấm tab Đăng lên khi chưa qua pha reload");
    assert.equal(setFileDuringReload, 0, "không được chọn file 6 trên DOM cũ trước khi reload xong");
    assert.equal(daChonAtReloadEnd, 5, "file 6 chỉ được chọn sau khi reload xong");
    assert.deepEqual(daChon.map((x) => x.base), files.map((f) => up.tenFileTuDuongDan(f)));
    assert.equal(ketQua().length, 1);
    assert.equal(ketQua()[0].data.ok, true);
    assert.match(ketQua()[0].data.tomTat, /6\/6 file/);
  } finally {
    Object.assign(up.HAN_UPLOAD_SP, savedHan);
    chrome.tabs.reload = savedReload;
    chrome.tabs.get = savedGet;
  }
});
