// Xoá nhiều SP qua check đơn (bước 4): Hub trả `pending` đã LỌC (chỉ SP chưa có kết quả) — prepareDeleteLive chỉ lập kế hoạch cho đúng các SP đó,
// không đụng SP Hub đã báo xoá / chưa xoá ở các lượt trước dù chúng còn (hoặc không còn) trên live.
import test from "node:test";
import assert from "node:assert/strict";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { readSrc } from "./read-src.mjs";

const SRC = readSrc(fileURLToPath(new URL("../sync-core.js", import.meta.url)));
const ctx0 = vm.createContext({ URL, Date, Math, JSON, Number, String, Array, Object, Set, Map, Error, Promise, encodeURIComponent, console });
vm.runInContext(SRC, ctx0);
const core = ctx0.__shopeeSellerSyncCore;
const ok = (data) => ({ code: 0, message: "succ", data });

test("prepareDeleteLive: pending đã lọc (còn 3/10 SP) ⇒ kế hoạch chỉ 3 SP đó", async () => {
  const allLive = Array.from({ length: 10 }, (_, i) => 46_522_336_800 + i);
  const remaining = allLive.slice(7);   // 7 SP đầu đã có kết quả ở lượt trước ⇒ Hub không trả lại
  const fetchJson = async (url) => {
    const u = new URL(url);
    if (u.pathname === "/api/selleraccount/shop_info/") return ok({ shop_id: 7, name: "shop7" });
    if (u.pathname.endsWith("/search_product_list")) return ok({ products: allLive.map((id) => ({ id, name: `L${id}`, parent_sku: `S${id}` })), page_info: { cursor: "", total: allLive.length } });
    if (u.pathname.endsWith("/get_draft_product_list")) return ok({ products: [], page_info: { total: 0, page_number: 1 } });
    throw new Error("URL lạ " + url);
  };
  const getPending = async () => ({ ok: true, pending: { requestId: 5, shopId: 7, createdAt: "2026-12-03T01:00:00Z", days: 90, items: remaining.map((id) => ({ itemId: id, sku: `S${id}`, name: `L${id}` })), excluded: [], mode: "manual" } });
  const prep = await core.prepareDeleteLive({ fetchJson, getPending, cds: "cds", sleep: async () => {}, random: () => 0.5, log: () => {} });
  assert.equal(prep.ok, true, prep.error);
  assert.equal(JSON.stringify(prep.plan.items.map((i) => i.id)), JSON.stringify(remaining));
  assert.equal(prep.plan.requested, 3);
});
