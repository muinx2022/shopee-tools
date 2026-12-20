using Npgsql;

namespace Shopee.Hub;

/// <summary>
/// Kho dữ liệu SẢN PHẨM trên Postgres (Docker chạy cạnh hub trong VM) — thay dần workbook Excel sync-qua-file.
/// Hạng mục này CHỈ là HẠ TẦNG: connect + migration + ping; API /products/* làm ở hạng mục sau. SQL viết TAY
/// như <see cref="HubDatabase"/> (không ORM). Hub KHÔNG được crash nếu Postgres chưa lên (lúc VM boot, Docker có
/// thể lên SAU hub) → <see cref="ProductDbInitService"/> retry; <see cref="IsReady"/>=false tới khi migrate xong.
///
/// Ghi chú nghiệp vụ (bảng product_rows/product_sheets ở migration 1):
///  - <c>row_no</c> = số dòng TUYỆT ĐỐI giữ nguyên từ Excel (header dòng 1, data từ dòng 2) → migration lossless.
///  - Mọi cột dữ liệu để <c>text</c> để copy nguyên trạng từ Excel; runner phía client tự parse số/tiền.
///  - <c>sheet</c> = tên sheet cũ, là ĐỊNH DANH shop, khớp ledger key hiện tại.
/// </summary>
public sealed partial class ProductDb : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Danh sách migration áp TUẦN TỰ theo version; bản đã ghi trong schema_version thì bỏ qua.
    /// (Style SQL-tay như <see cref="HubDatabase.EnsureSchema"/>; Postgres chạy DDL trong transaction nên
    /// mỗi bản áp nguyên-khối hoặc rollback sạch.)</summary>
    private static readonly (int Version, string Sql)[] Migrations =
    {
        (1, @"
CREATE TABLE product_rows (
  id             bigserial PRIMARY KEY,
  account_id     text NOT NULL,
  sheet          text NOT NULL,
  row_no         int  NOT NULL,
  link           text,
  price_original text,
  price_sale     text,
  sku            text,
  item_id        text,
  name_original  text,
  name_rewritten text,
  category       text,
  shop_name      text,
  rating         text,
  sold_month     text,
  likes          text,
  reviews        text,
  region         text,
  image          text,
  meta_shop_id   text,
  meta_item_id   text,
  extra          jsonb,
  rewritten_at   timestamptz,
  updated_at     timestamptz NOT NULL DEFAULT now(),
  updated_by     text,
  UNIQUE (account_id, sheet, row_no)
);
CREATE INDEX ix_pr_acct_sheet ON product_rows(account_id, sheet);
CREATE INDEX ix_pr_item ON product_rows(item_id);
CREATE TABLE product_sheets (
  account_id  text NOT NULL,
  sheet       text NOT NULL,
  source_file text,
  imported_at timestamptz,
  updated_at  timestamptz,
  PRIMARY KEY (account_id, sheet)
);"),
        // Lịch sử "đã bán" của 1 dòng — keyed theo VỊ TRÍ dòng (account_id, sheet, row_no) KHỚP product_rows.
        // Tách bảng riêng (không nhét cột vào product_rows) để RE-IMPORT ghi đè product_rows KHÔNG xoá lịch sử bán
        // (cùng sản phẩm nằm cùng chỗ vẫn giữ số đã bán); CHỈ xoá DÒNG chủ động (DeleteRows*) mới xoá kèm bản ghi này.
        (2, @"
CREATE TABLE product_sold (
  account_id    text NOT NULL,
  sheet         text NOT NULL,
  row_no        int  NOT NULL,
  sold_count    int  NOT NULL DEFAULT 0,
  first_sold_at timestamptz,
  last_sold_at  timestamptz,
  PRIMARY KEY (account_id, sheet, row_no)
);"),
        // Tiến độ per-SP của 2 workflow đẩy-lên-BigSeller (resume xuyên kill/restart, KHỚP OpProgressStore phía
        // client): store_imported_at = mốc đã Import-to-store dòng này (import lại là SAI → GetImportIds LỌC bỏ);
        // store_updated_at/store_updated_name = mốc + TÊN đã update lên. record-map loại dòng có store_updated_name
        // TRÙNG name_rewritten hiện tại (đổi tên sau đó → store_updated_name lệch → tự vào lại diện update).
        (3, @"
ALTER TABLE product_rows ADD COLUMN store_imported_at  timestamptz;
ALTER TABLE product_rows ADD COLUMN store_updated_at   timestamptz;
ALTER TABLE product_rows ADD COLUMN store_updated_name text;"),
        // Dữ liệu SP Shopee do app Harvest cào (JSON PDP get_pc ở raw, ~60–80 KB/SP — jsonb chuẩn hoá thứ tự key +
        // khoảng trắng nên KHÔNG tính lại được raw_hash từ raw; raw_hash = hash chuỗi client gửi) + bảng nối dòng
        // nguồn → SP. Khoá SP theo item_id của Shopee (1 SP cào từ nhiều shop đích vẫn là 1 bản ghi). Giá VND (client
        // đã chia 100000). harvested_at = lúc CLIENT cào (cả 2 bảng) — bản cũ hơn không ghi đè bản mới. Không có cột tồn kho/đã bán: JSON công khai luôn trả null. sources KHÔNG đặt FK sang
        // harvested_products — ghi cùng transaction ở UpsertHarvestedAsync nên không mồ côi.
        (4, @"
CREATE TABLE harvested_products (
  item_id               bigint PRIMARY KEY,
  shop_id               bigint NOT NULL,
  url                   text,
  name                  text,
  cat_id                bigint,
  category_ids          jsonb,
  brand_id              bigint,
  price_min             bigint,
  price_max             bigint,
  price_before_discount bigint,
  tier_count            int,
  model_count           int,
  image_urls            jsonb,
  video_urls            jsonb,
  size_chart_url        text,
  raw                   jsonb NOT NULL,
  raw_hash              text  NOT NULL,
  machine_id            text,
  harvested_at          timestamptz NOT NULL,
  harvest_count         int   NOT NULL DEFAULT 1,
  first_seen_at         timestamptz NOT NULL DEFAULT now(),
  updated_at            timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE harvested_product_sources (
  account_id   text   NOT NULL,
  sheet        text   NOT NULL,
  row_no       int    NOT NULL,
  item_id      bigint NOT NULL,
  url          text,
  harvested_at timestamptz NOT NULL DEFAULT now(),
  UNIQUE (account_id, sheet, row_no)
);
CREATE INDEX ix_hps_item ON harvested_product_sources(item_id);"),
        // Dòng nguồn → SP khoá theo SP chứ không theo VỊ TRÍ dòng: (account_id, sheet, item_id). Khoá cũ (… row_no) để SP
        // B lưu vào đúng số dòng của SP A (workbook dời dòng / chèn) GHI ĐÈ mất liên kết "A thuộc shop đích" — bước up lên
        // Shopee sau này cần đúng liên kết đó. row_no giờ là dòng thấy SP gần nhất (thông tin). Gộp trùng TRƯỚC khi đổi
        // khoá: mỗi (account_id, sheet, item_id) giữ bản harvested_at mới nhất (bằng nhau → ctid lớn hơn).
        (5, @"
DELETE FROM harvested_product_sources a
USING harvested_product_sources b
WHERE a.account_id = b.account_id AND a.sheet = b.sheet AND a.item_id = b.item_id
  AND (a.harvested_at < b.harvested_at OR (a.harvested_at = b.harvested_at AND a.ctid < b.ctid));
ALTER TABLE harvested_product_sources DROP CONSTRAINT IF EXISTS harvested_product_sources_account_id_sheet_row_no_key;
ALTER TABLE harvested_product_sources ADD CONSTRAINT ux_hps_acct_sheet_item UNIQUE (account_id, sheet, item_id);
CREATE INDEX ix_hps_acct_sheet_row ON harvested_product_sources(account_id, sheet, row_no);"),
        // GĐ10: "SP trên Shopee" của từng shop — extension shopee-seller-sync đẩy ảnh chụp danh sách SP trên Seller Centre (xem
        // ProductDb.SellerShops.cs). Khoá shop = shop_id Shopee. seller_shops = thông tin shop + lần CHỐT gần nhất; seller_shop_products
        // = từng SP (gone_at khác null = lượt chốt sau không thấy); seller_shop_sync_runs = lượt đang gửi theo phần (mốc bắt đầu +
        // các phần đã nhận) để chốt đúng khi đủ phần. Index SKU theo upper(btrim) trên CẢ SP đã mất — đường chống trùng (by-sku) so không phân biệt hoa thường và trả cả SP
        // đã mất (có thể đang ở tab chưa quét: Vi phạm / Đã ẩn). shopee_created_at / shopee_modified_at = mốc tạo / sửa trên Shopee nếu
        // extension đọc được (tên trường của Shopee là đoán), null nếu không.
        (6, @"
CREATE TABLE IF NOT EXISTS seller_shops (
  shop_id                bigint PRIMARY KEY,
  shop_name              text,
  shop_user_id           bigint,
  last_sync_at           timestamptz,
  last_sync_id           text,
  last_complete_statuses jsonb,
  updated_at             timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS seller_shop_products (
  shop_id      bigint NOT NULL,
  item_id      bigint NOT NULL,
  shop_name    text,
  shop_user_id bigint,
  name         text,
  parent_sku   text,
  status       text   NOT NULL,
  price_min    bigint,
  price_max    bigint,
  stock        bigint,
  cover_image  text,
  variations   jsonb,
  shopee_created_at  timestamptz,
  shopee_modified_at timestamptz,
  synced_at    timestamptz NOT NULL,
  gone_at      timestamptz,
  last_sync_id text,
  PRIMARY KEY (shop_id, item_id)
);
-- Bản dev cũ của migration này đã tạo bảng thiếu các cột thêm muộn (cột mới nằm trong CREATE TABLE trên, ALTER ở đây cho bảng đã có).
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS shopee_created_at  timestamptz;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS shopee_modified_at timestamptz;
CREATE INDEX IF NOT EXISTS ix_ssp_shop_sku ON seller_shop_products(shop_id, upper(btrim(parent_sku)));
CREATE TABLE IF NOT EXISTS seller_shop_sync_runs (
  shop_id      bigint NOT NULL,
  sync_id      text   NOT NULL,
  started_at   timestamptz NOT NULL,
  parts        int[]  NOT NULL DEFAULT '{}',
  finalized_at timestamptz,
  PRIMARY KEY (shop_id, sync_id)
);"),
        // GĐ10 (vòng 5): máy dev đã áp bản CŨ của migration 6 (user_version đã = 6 nên 6 không chạy lại): thêm các cột muộn + dựng lại chỉ mục SKU
        // theo upper(btrim) trên cả SP đã mất. Idempotent — máy mới (6 vừa chạy) cũng qua bước này vô hại.
        (7, @"
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS shopee_created_at  timestamptz;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS shopee_modified_at timestamptz;
DROP INDEX IF EXISTS ix_ssp_shop_sku;
CREATE INDEX ix_ssp_shop_sku ON seller_shop_products(shop_id, upper(btrim(parent_sku)));"),
        // GĐ7.3: cột has_video = SP có video hay không, để app đăng/cập nhật SP lọc thẳng SP có video thay vì đọc lại raw từng SP.
        // Luật nằm ở HÀM harvest_has_video(raw) — MỘT chỗ cho cả backfill dưới đây lẫn upsert (UpsertHarvestedAsync gọi lại hàm này
        // trên raw đã qua HarvestRawGuard, KHÔNG tin cờ client): data.product_images.video là object và có ít nhất một dấu hiệu
        // trong {vid ≠ rỗng, video_id ≠ rỗng, default_format ≠ null, formats không rỗng, duration > 0}. Đổi luật sau này = migration
        // mới CREATE OR REPLACE hàm + backfill lại. Bước cuối: SP chỉ có video_id dạng ĐƯỜNG DẪN (default_format và formats rỗng →
        // client cũ không rút được link) được dựng link CDN theo đúng luật của ShopeePdpParser / pdp-clean.js: video_id chứa '/'
        // hoặc kết thúc .mp4 → https://mms.vod.susercontent.com/ + video_id (bỏ '/' đầu; đã là http(s):// thì giữ nguyên). Dạng hex
        // cũ (không có '/', không .mp4) không dựng được → video_urls để rỗng nhưng has_video vẫn true. KHÔNG đụng updated_at /
        // harvest_count: raw không đổi, chỉ sửa cột rút ra. Cắt video_id bằng regexp_replace với đúng tập khoảng trắng của C# string.Trim()
        // / dotNetTrim (btrim chỉ cắt dấu cách nên tab, xuống dòng, NBSP, U+0085… làm link dính rác). Không đặt chỉ mục: ~57% dòng là true (không chọn lọc) và mọi truy vấn
        // đọc đi qua khoá chính item_id. Idempotent (IF NOT EXISTS / OR REPLACE): chạy lại trên DB đã có cột vẫn đúng.
        (8, @"
ALTER TABLE harvested_products ADD COLUMN IF NOT EXISTS has_video boolean NOT NULL DEFAULT false;
CREATE OR REPLACE FUNCTION harvest_has_video(j jsonb) RETURNS boolean
LANGUAGE sql IMMUTABLE AS $fn$
SELECT coalesce((
  SELECT jsonb_typeof(v) = 'object' AND (
       coalesce(v->>'vid', '') <> ''
    OR coalesce(v->>'video_id', '') <> ''
    OR coalesce(jsonb_typeof(v->'default_format'), 'null') <> 'null'
    OR CASE jsonb_typeof(v->'formats')
         WHEN 'array' THEN jsonb_array_length(v->'formats') > 0
         WHEN 'object' THEN v->'formats' <> '{}'::jsonb
         ELSE false END
    OR CASE WHEN jsonb_typeof(v->'duration') = 'number' THEN (v->>'duration')::numeric > 0 ELSE false END)
  FROM (SELECT j #> '{data,product_images,video}' AS v) s), false)
$fn$;
UPDATE harvested_products SET has_video = harvest_has_video(raw) WHERE has_video IS DISTINCT FROM harvest_has_video(raw);
UPDATE harvested_products p SET video_urls = jsonb_build_array(
    CASE WHEN x.id ~* '^https?://' THEN x.id ELSE 'https://mms.vod.susercontent.com/' || ltrim(x.id, '/') END)
FROM (SELECT item_id, regexp_replace(raw #>> '{data,product_images,video,video_id}',
                    '^[\t-\r \u0085   -     　]+|[\t-\r \u0085   -     　]+$', '', 'g') AS id
      FROM harvested_products
      WHERE jsonb_typeof(raw #> '{data,product_images,video}') = 'object'
        AND jsonb_typeof(raw #> '{data,product_images,video,video_id}') = 'string'
        AND coalesce(raw #>> '{data,product_images,video,default_format,url}', '') = ''
        AND NOT EXISTS (
          SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(raw #> '{data,product_images,video,formats}') = 'array'
                                                   THEN raw #> '{data,product_images,video,formats}' ELSE '[]'::jsonb END) f
          WHERE coalesce(f->>'url', '') <> '')) x
WHERE p.item_id = x.item_id
  AND (p.video_urls IS NULL OR jsonb_typeof(p.video_urls) <> 'array' OR jsonb_array_length(p.video_urls) = 0)
  AND ltrim(x.id, '/') <> ''
  AND (x.id LIKE '%/%' OR lower(x.id) LIKE '%.mp4');"),
        // GĐ15 "Shopee Product Man": (1) seller_shops.orders_shop_id = id shop bên app check đơn (bảng shops SQLite của Hub, KHÔNG phải
        // shop_id Shopee) đã ghép với shop bán này — dùng chung mọi máy; không có khoá ngoại vì hai CSDL khác nhau (Hub tự kiểm tồn tại
        // lúc PUT). (2) seller_shop_products.first_seen_at = mốc bắt đầu đợt ĐANG HOẠT ĐỘNG hiện tại của SP (upsert: giữ qua các lượt, đặt lại khi SP mất rồi hiện lại hoặc chuyển sang live — xem ProductDb.SellerShops.cs), backfill bằng
        // synced_at hiện có (làm SP cũ trông "mới" hơn thật → lọc ra ít hơn, phía an toàn). Idempotent: ADD COLUMN IF NOT EXISTS + backfill
        // chỉ chạm dòng còn NULL.
        (9, @"
ALTER TABLE seller_shops ADD COLUMN IF NOT EXISTS orders_shop_id bigint;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS first_seen_at timestamptz;
UPDATE seller_shop_products SET first_seen_at = synced_at WHERE first_seen_at IS NULL;"),
        // GĐ15 đợt 2: yêu cầu xoá SP đang hoạt động (app tạo → extension xoá trên Seller Centre → báo kết quả; xem ProductDb.SellerShopDeletes.cs).
        // seller_shop_delete_requests = một yêu cầu (status pending / done / cancelled; excluded_count = số SP Hub loại lúc tạo);
        // seller_shop_delete_request_items = các SP của yêu cầu (sku / name chụp lúc tạo, outcome = deleted / not-deleted khi extension báo,
        // null = chưa biết). Unique index MỘT PHẦN: mỗi shop chỉ có một yêu cầu pending. Không khoá ngoại tới seller_shop_products (dòng SP bị
        // gỡ hẳn sau khi xoá, yêu cầu vẫn phải giữ). Idempotent: IF NOT EXISTS.
        (10, @"
CREATE TABLE IF NOT EXISTS seller_shop_delete_requests (
  id                bigserial PRIMARY KEY,
  shop_id           bigint NOT NULL,
  status            text NOT NULL,
  days              int NOT NULL,
  created_at        timestamptz NOT NULL DEFAULT now(),
  finished_at       timestamptz,
  deleted_count     int,
  not_deleted_count int,
  stopped           bool,
  message           text,
  excluded_count    int NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_ssdr_shop_created ON seller_shop_delete_requests(shop_id, created_at DESC);
CREATE UNIQUE INDEX IF NOT EXISTS ux_ssdr_shop_pending ON seller_shop_delete_requests(shop_id) WHERE status = 'pending';
CREATE TABLE IF NOT EXISTS seller_shop_delete_request_items (
  request_id bigint NOT NULL REFERENCES seller_shop_delete_requests(id) ON DELETE CASCADE,
  item_id    bigint NOT NULL,
  sku        text,
  name       text,
  outcome    text,
  PRIMARY KEY (request_id, item_id)
);"),
        // GĐ15 đợt 2 vòng sửa 1: yêu cầu xoá nhớ shop check đơn đang ghép LÚC TẠO (orders_shop_id — ghép đổi sau đó thì pending trả 409 orders-shop-changed;
        // null = không rõ → coi là đã đổi, phía an toàn) (vòng sửa 3 đã BỎ cột allow_order_gap cùng ngoại lệ "shop bán chậm" — migration chưa deploy nên sửa thẳng). Migration RIÊNG (không sửa 10)
        // để DB đã áp bản 10 vẫn lên được. Idempotent: ADD COLUMN IF NOT EXISTS.
        (11, @"
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS orders_shop_id bigint;"),
        // GĐ15 đợt 2b: chế độ của yêu cầu xoá — 'unsold' (đường lọc "không bán được", mặc định cho hàng cũ + app cũ) / 'manual' (xoá thủ công không qua lọc: không ghép shop,
        // không đọc sales; orders_shop_id lưu null, days lưu 0). Migration 11 đã deploy nên cột mới nằm ở 12. Idempotent: ADD COLUMN IF NOT EXISTS.
        (12, @"
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS mode text NOT NULL DEFAULT 'unsold';"),
        // Đọc dần vòng sửa 2 (C3): mốc Hub nhận kết quả xoá thành công của TỪNG SP trong yêu cầu xoá (removed_at). Phần tạm đọc dần mang tuổi của lúc đọc (observedAgeMs) và Hub bỏ qua SP bị gỡ cứng SAU lúc đó;
        // dùng finished_at của yêu cầu thì sai với yêu cầu đã HUỶ mà extension vẫn xoá xong rồi báo verified muộn (finished_at = lúc huỷ). Dòng cũ để NULL ⇒ so bằng finished_at như trước. Số mới (13) — không đụng
        // migration đã deploy. Idempotent: ADD COLUMN IF NOT EXISTS.
        (13, @"
ALTER TABLE seller_shop_delete_request_items ADD COLUMN IF NOT EXISTS removed_at timestamptz;"),
        // Xoá SP tự động bởi app check đơn: (1) confirmed_count = SỐ NGƯỜI DÙNG ĐÃ GÕ xác nhận trên Product Man (null = yêu cầu cũ / app cũ ⇒ check đơn KHÔNG tự xoá; chỉ extension xoá như trước);
        // (2) claimed_by + claim_until = giữ chỗ (lease) để hai bên (check đơn / extension seller-sync) không xoá cùng lúc — status vẫn 'pending'; kết quả chỉ nhận từ bên giữ chỗ hoặc khi lease hết hạn.
        // Idempotent: ADD COLUMN IF NOT EXISTS.
        (14, @"
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS confirmed_count int;
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS claimed_by text;
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS claim_until timestamptz;"),
        // Xoá NHIỀU SP theo phần (plans/2026-12-03-xoa-nhieu-sp-qua-check-don.md): progress_at = lần check đơn báo tiến độ (POST …/progress) gần nhất của yêu cầu (trước 2026-12-11 hạn 24 giờ tính từ mốc này; nay không còn hạn). Chỉ thêm cột nên an toàn khi deploy lên DB đã có dữ liệu. Idempotent: ADD COLUMN IF NOT EXISTS.
        (15, @"
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS progress_at timestamptz;"),
        // Tra SKU → dòng Product Man theo upper(btrim(sku)) (POST /products/by-skus — app Upload gắn video tra item gốc khi sổ đã xuất cục bộ thiếu). Chỉ thêm index nên an toàn khi deploy lên DB đã có dữ liệu. Idempotent: IF NOT EXISTS.
        (16, @"
CREATE INDEX IF NOT EXISTS ix_pr_sku_upper ON product_rows (upper(btrim(sku)));"),
        // Đồng bộ thêm SP "Vi phạm" + "Chờ duyệt" (2026-12-11): 4 cột tuỳ chọn của SP trạng thái 'violation' (violation_type = banned / deboosted / deleted; violation_kind = loại vi phạm Shopee ghi;
        // violation_reason; violation_deadline = hạn sửa / khiếu nại). Trạng thái 'violation' / 'reviewing' là chữ tự do trong cột status nên KHÔNG cần đổi gì khác. Cột NULL cho mọi dòng cũ + extension cũ.
        // Chỉ thêm cột nên an toàn khi deploy lên DB đã có dữ liệu. Idempotent: ADD COLUMN IF NOT EXISTS.
        (17, @"
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS violation_type     text;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS violation_kind     text;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS violation_reason   text;
ALTER TABLE seller_shop_products ADD COLUMN IF NOT EXISTS violation_deadline timestamptz;"),
        // Tự xoá SP đang bán theo yêu cầu (2026-12-11, vòng sửa phản biện): auto_delete = Product Man MỚI gửi `autoDelete:true` khi tạo yêu cầu (đã gõ số xác nhận) ⇒ app được TỰ xoá yêu cầu này
        // và yêu cầu không hết hạn 24 giờ. Client cũ không gửi ⇒ false ⇒ KHÔNG bao giờ tự xoá + vẫn hết hạn 24 giờ như trước. Mặc định false cho mọi dòng cũ (yêu cầu đang nằm trên Hub không đột nhiên bị app tự xoá).
        // Chỉ thêm cột nên an toàn khi deploy lên DB đã có dữ liệu. Idempotent: ADD COLUMN IF NOT EXISTS.
        (18, @"
ALTER TABLE seller_shop_delete_requests ADD COLUMN IF NOT EXISTS auto_delete boolean NOT NULL DEFAULT false;"),
    };

    /// <summary>Version lớn nhất trong danh sách migration (test so với đây thay vì số cứng).</summary>
    internal static int LatestMigrationVersion => Migrations.Max(m => m.Version);

    public ProductDb(string connString)
    {
        // Pooling mặc định (Npgsql bật sẵn) → connection tái dùng cho ping/migrate/API sau.
        _dataSource = NpgsqlDataSource.Create(connString);
    }

    /// <summary>true SAU khi <see cref="InitAsync"/> (connect + migrate) thành công. /health + API sau đọc cờ này.</summary>
    public bool IsReady { get; private set; }

    /// <summary>SELECT 1 với timeout ngắn ~2s. KHÔNG ném — trả false khi lỗi (dùng cho /health, không được treo).</summary>
    public async Task<bool> PingAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            await using var cmd = _dataSource.CreateCommand("SELECT 1;");
            await cmd.ExecuteScalarAsync(cts.Token);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Mở connection, chạy migration, set <see cref="IsReady"/>. Lỗi thì NÉM (caller lo retry).</summary>
    public async Task InitAsync(CancellationToken ct)
    {
        await using var conn = await _dataSource.OpenConnectionAsync(ct);
        await ApplyMigrationsAsync(conn, ct);
        IsReady = true;
    }

    /// <summary>Bật UNIQUE INDEX per-shop cho SKU: (account_id, sheet, btrim(sku)) trên dòng SKU non-blank — trùng
    /// GIỮA các shop vẫn hợp lệ (cùng catalog nhiều shop). KHÔNG nằm trong <see cref="Migrations"/> vì fail (data cũ
    /// còn trùng TRONG shop) sẽ khiến migration retry mãi → chặn <see cref="IsReady"/>; ở đây gọi RỜI sau InitAsync,
    /// lỗi chỉ log-warning. <c>IF NOT EXISTS</c> → idempotent (đã có thì no-op). Trả null khi thành công; message lỗi
    /// (thường là còn trùng SKU trong shop) khi không tạo được.</summary>
    public async Task<string?> TryEnsureSkuIndexAsync(CancellationToken ct)
    {
        const string sql = @"
CREATE UNIQUE INDEX IF NOT EXISTS ux_pr_shop_sku
ON product_rows (account_id, sheet, btrim(sku))
WHERE NULLIF(btrim(sku),'') IS NOT NULL;";
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static async Task ApplyMigrationsAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        // Bảng theo dõi bản đã áp (như user_version của SQLite nhưng nhiều-bản).
        await using (var c = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS schema_version(version int PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());", conn))
            await c.ExecuteNonQueryAsync(ct);

        var applied = new HashSet<int>();
        await using (var c = new NpgsqlCommand("SELECT version FROM schema_version;", conn))
        await using (var rd = await c.ExecuteReaderAsync(ct))
            while (await rd.ReadAsync(ct)) applied.Add(rd.GetInt32(0));

        // Áp bản còn thiếu, MỖI bản trong 1 transaction (DDL + ghi schema_version cùng commit → idempotent).
        foreach (var (version, sql) in Migrations.OrderBy(m => m.Version))
        {
            if (applied.Contains(version)) continue;
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using (var c = new NpgsqlCommand(sql, conn, tx))
                await c.ExecuteNonQueryAsync(ct);
            await using (var c = new NpgsqlCommand("INSERT INTO schema_version(version) VALUES($1);", conn, tx))
            {
                c.Parameters.AddWithValue(version);
                await c.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }
    }

    public async ValueTask DisposeAsync() => await _dataSource.DisposeAsync();
}
