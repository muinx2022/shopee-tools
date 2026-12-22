import test from "node:test";
import assert from "node:assert/strict";
import { dungMoiTruong, nap } from "./moi-truong.mjs";

const st = dungMoiTruong();
const savedStorage = [];
globalThis.chrome.storage.session.set = (obj) => {
  savedStorage.push(structuredClone(obj));
};

const { ctx } = await nap("core.js");
const { doCloseWorkerShopTabs } = await nap("flow-shop.js");

function reset() {
  st.datLai();
  savedStorage.length = 0;
  ctx.listTabId = 1;
  ctx.shopTabId = 10;
  ctx.workerShopTabs = { 2: 20, 3: 30, 4: 40 };
  ctx.theHeWorkerTabs = 0;
  st.them(1, "https://banhang.shopee.vn/portal/shop");
  st.them(10, "https://banhang.shopee.vn/portal/product/list/live/all");
  st.them(20, "https://banhang.shopee.vn/portal/product/list/live/all");
  st.them(30, "https://banhang.shopee.vn/portal/product/list/live/all");
  st.them(40, "https://banhang.shopee.vn/portal/product/list/live/all");
}

test("doCloseWorkerShopTabs voi keepTabSlot=3 dong tab 2 va 4, giu tab 3; goi lai khong keepTabSlot thi dong not tab 3", async () => {
  reset();

  await doCloseWorkerShopTabs({ token: "tok-keep-3", keepTabSlot: 3 });

  assert.deepEqual([...st.daDong].sort((a, b) => a - b), [20, 40]);
  assert.deepEqual(ctx.workerShopTabs, { 3: 30 });
  assert.deepEqual(savedStorage, [{ workerShopTabs: { 3: 30 } }]);
  assert.equal(ctx.theHeWorkerTabs, 1);
  assert.ok(st.tabs[1], "khong duoc dong listTabId");
  assert.ok(st.tabs[10], "khong duoc dong shopTabId");
  assert.ok(st.tabs[30], "phai giu nguyen tab 3");

  st.daDong.length = 0;
  await doCloseWorkerShopTabs({ token: "tok-close-all" });

  assert.deepEqual(st.daDong, [30]);
  assert.deepEqual(ctx.workerShopTabs, {});
  assert.deepEqual(savedStorage, [
    { workerShopTabs: { 3: 30 } },
    { workerShopTabs: {} },
  ]);
  assert.equal(ctx.theHeWorkerTabs, 2);
  assert.ok(st.tabs[1], "khong duoc dong listTabId");
  assert.ok(st.tabs[10], "khong duoc dong shopTabId");
});

test("doCloseWorkerShopTabs voi keepTabSlot khong hop le hoac khong co trong map van dong sach toan bo tab phu", async () => {
  reset();
  await doCloseWorkerShopTabs({ token: "tok-miss", keepTabSlot: 5 });
  assert.deepEqual([...st.daDong].sort((a, b) => a - b), [20, 30, 40]);
  assert.deepEqual(ctx.workerShopTabs, {});
  assert.deepEqual(savedStorage, [{ workerShopTabs: {} }]);

  reset();
  await doCloseWorkerShopTabs({ token: "tok-slot1", keepTabSlot: 1 });
  assert.deepEqual([...st.daDong].sort((a, b) => a - b), [20, 30, 40]);
  assert.deepEqual(ctx.workerShopTabs, {});
  assert.deepEqual(savedStorage, [{ workerShopTabs: {} }]);
});
