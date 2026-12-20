using System.Globalization;

namespace Shopee.Core.MassUpload;

/// <summary>
/// Hàm thuần: <see cref="ShopeeListing"/> → các dòng file Đăng Hàng Loạt (plan GĐ2 bước 2 + "Chốt thiết kế sau GĐ0").
/// Luật "cắt cho vừa, ghi log": mỗi lần cắt sinh một warning, SP vẫn đăng; chỉ <see cref="MassUploadSkip"/> khi không cứu
/// được (tên/mô tả quá ngắn, không còn model, ngành ngoài bản mẫu, ảnh chưa sẵn sàng…). Giới hạn ở
/// <see cref="MassUploadLimits"/>. Ảnh không tự dựng URL: đi qua resolver (id ảnh gốc → <see cref="ImageResolution"/>; bước
/// đệm MD5 ở GĐ2b quyết định URL) — luật Ready / Pending / Failed xem <see cref="Map(ShopeeListing, MassUploadDefaults, TemplateSchema, Func{string, ImageResolution}, AttributeDictionary?, MassUploadLimits?)"/>.
/// </summary>
public static class MassUploadMapper
{
    public const string ColCategory = "ps_category";
    public const string ColName = "ps_product_name";
    public const string ColDescription = "ps_product_description";
    public const string ColParentSku = "ps_sku_parent_short";
    public const string ColVariationGroup = "et_title_variation_integration_no";
    public const string ColTier1Name = "et_title_variation_1";
    public const string ColTier1Option = "et_title_option_for_variation_1";
    public const string ColTier1Image = "et_title_image_per_variation";
    public const string ColTier2Name = "et_title_variation_2";
    public const string ColTier2Option = "et_title_option_for_variation_2";
    public const string ColPrice = "ps_price";
    public const string ColStock = "ps_stock";
    public const string ColSizeChartImage = "et_title_size_chart";
    public const string ColCoverImage = "ps_item_cover_image";
    public const string ColImagePrefix = "ps_item_image_";
    public const string ColWeight = "ps_weight";
    public const string ColLength = "ps_length";
    public const string ColWidth = "ps_width";
    public const string ColHeight = "ps_height";
    /// <summary>Kênh vận chuyển Nhanh (5001) và Hàng Cồng Kềnh (5004). Vtinho 2026-12-04: để trống → bản nháp không có kênh
    /// vận chuyển (validation_flag thiếu bit 8), nút "Hiển thị" bị mờ. Chỉ ghi khi bản mẫu của shop CÓ cột (mỗi shop một bộ kênh).</summary>
    public const string ColChannelNhanh = "channel_id.5001";
    public const string ColChannelCongKenh = "channel_id.5004";
    /// <summary>Giá trị bật kênh. Shopee từ chối "Mở" (channelToggleStr[Mở]) — phải là "Bật".</summary>
    public const string ChannelOnValue = "Bật";

    /// <summary>Lý do bỏ SP khi bật <c>dropOutOfStock</c> mà SP hết hàng (mọi model <c>has_stock=false</c>, hoặc sau mọi bước lọc
    /// không còn dòng nào còn hàng). Không chứa chữ "ảnh" để lượt xuất xếp vào nhóm SP bỏ vì lý do khác.</summary>
    public const string OutOfStockReason = "SP hết hàng (lúc cào)";

    /// <summary>Map với resolver kiểu cũ (URL hoặc null): null = ảnh chưa sẵn sàng (<see cref="ImageReadiness.Pending"/>).</summary>
    public static MassUploadMapResult Map(ShopeeListing listing, MassUploadDefaults defaults, TemplateSchema schema,
        Func<string, string?> resolveImageUrl, AttributeDictionary? dictionary = null, MassUploadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(resolveImageUrl);
        return Map(listing, defaults, schema, id => ImageResolution.FromUrl(resolveImageUrl(id)), dictionary, limits);
    }

    /// <summary>Map một SP. NÉM <see cref="ArgumentException"/> khi cấu hình thiếu khoá ảnh bảng size (lỗi cấu hình của cả
    /// lượt, không phải của SP).
    /// <para>Ảnh qua <paramref name="resolveImage"/> (id ảnh gốc / khoá ảnh bảng size → <see cref="ImageResolution"/>):</para>
    /// <list type="bullet">
    /// <item>Ảnh SP đi theo thứ tự gốc, lấy tối đa <see cref="MassUploadLimits.MaxImages"/> ảnh Ready: ảnh Failed bị bỏ
    /// (warning, ảnh kế tiếp lên thay — kể cả làm bìa); gặp ảnh Pending trước khi đủ → Skip "ảnh chưa sẵn sàng"; không còn
    /// ảnh nào → Skip. Vì ảnh sau có thể lên thay, bước đệm phải nhận MỌI ảnh của SP.</item>
    /// <item>Ảnh lựa chọn: có ảnh Pending → Skip; có ảnh Failed → bỏ cả cột ảnh lựa chọn (all-or-none) + warning.</item>
    /// <item>Ảnh bảng size: Pending hoặc Failed → Skip (Failed = lỗi cấu hình ảnh bảng size).</item>
    /// </list>
    /// <para>Phân loại (GĐ8b): SP thuộc ngành cấp 1 có danh sách chuẩn (<paramref name="variationStandard"/>, mặc định
    /// <see cref="VariationStandard.Default"/>) thì tên nhóm / lựa chọn khớp chuẩn được ghi bằng MÃ; ghi chú "phân loại chuẩn: x/y" vào
    /// <see cref="MassUploadProduct.Notes"/>. Chỉ đổi chuỗi, không đổi thứ tự — dòng và ảnh theo lựa chọn giữ nguyên.</para>
    /// <para>SKU sản phẩm (<see cref="ColParentSku"/>) và mã gom dòng phân loại (<see cref="ColVariationGroup"/>) = <paramref name="parentSku"/>
    /// (GĐ10: SKU <c>B#####</c> của file nguồn — khoá nối với SP trên shop); null / rỗng = itemId (cách cũ, cho chỗ gọi chưa có SKU).</para>
    /// <para><paramref name="dropOutOfStock"/> (mặc định false = y như cũ) dựa trên <see cref="ListingModel.HasStock"/> (thiếu = còn hàng).
    /// Chỉ áp cho SP có ÍT NHẤT MỘT model <c>HasStock == false</c>; SP không có model nào hết hàng (kể cả mọi <c>HasStock</c> thiếu) đi
    /// đúng đường tắt, xuất y hệt từng byte như khi tắt. Với SP có model hết: SP mà mọi model hết → bỏ SP; SP không phân loại hết → bỏ SP; có phân loại (1 hoặc 2 nhóm) → bỏ lựa chọn mà mọi model của nó
    /// hết: lựa chọn bị loại được tính trước cắt trần rồi cả pipeline chạy lại từ đầu cho tới khi không còn lựa chọn nào toàn tồn 0
    /// (xem <c>SolveOutOfStock</c>); tổ hợp hết lẻ ở SP 2 nhóm GIỮ dòng nhưng ghi tồn kho 0 (để ma trận đủ tổ hợp); trùng tổ hợp thì
    /// giữ model còn hàng (giá trong khoảng). Sau mọi bước lọc mà không còn dòng nào còn hàng → bỏ SP (<see cref="OutOfStockReason"/>).</para></summary>
    public static MassUploadMapResult Map(ShopeeListing listing, MassUploadDefaults defaults, TemplateSchema schema,
        Func<string, ImageResolution> resolveImage, AttributeDictionary? dictionary = null, MassUploadLimits? limits = null,
        VariationStandard? variationStandard = null, string? parentSku = null, bool dropOutOfStock = false)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(defaults);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(resolveImage);
        ValidateDefaults(defaults);
        dictionary ??= AttributeDictionary.Default;
        var lim = limits ?? MassUploadLimits.Default;
        var id = listing.ItemId;
        var sku = string.IsNullOrWhiteSpace(parentSku) ? id.ToString(CultureInfo.InvariantCulture) : parentSku.Trim();
        var warnings = new List<string>();

        var leaf = listing.LeafCategoryId;
        if (leaf <= 0) return new MassUploadSkip(id, "SP không có ngành hàng (item.categories rỗng)");
        if (schema.Kind == TemplateKind.Advanced && !schema.HasCategory(leaf))
            return new MassUploadSkip(id, $"ngành {leaf} không thuộc bản mẫu (ngành cấp 1 {schema.TopCategoryId})");

        // Tên (làm sạch + NFC TRƯỚC khi đo, để độ dài khớp đúng chữ writer ghi)
        var title = CollapseSpaces(MassUploadText.Clean(listing.Title));
        var name = CutAtWord(title, lim.MaxNameLength);
        if (name.Length < lim.MinNameLength) return new MassUploadSkip(id, $"tên SP dưới {lim.MinNameLength} ký tự: \"{name}\"");
        if (name != title) warnings.Add($"tên dài {title.Length} ký tự → cắt còn {name.Length}");

        // Mô tả
        var description = BuildDescription(listing, title, schema, dictionary, lim, warnings);
        if (description is null)
            return new MassUploadSkip(id, $"mô tả dưới {lim.MinDescriptionLength} ký tự kể cả khi thêm tên + thuộc tính");

        // Ảnh SP
        if (listing.Images.Count == 0) return new MassUploadSkip(id, "SP không có ảnh");

        // Cổng bỏ hết hàng: cách tính mới (SolveOutOfStock…) CHỈ áp cho SP có ít nhất một model has_stock=false. SP không có model nào hết
        // (kể cả mọi has_stock thiếu) đi đường tắt = y như khi tắt; từ đây mọi chỗ đọc cờ dùng `drop`, không dùng cờ gốc.
        var drop = dropOutOfStock && listing.Models.Any(m => m.HasStock == false);

        // Phân loại + giá
        var variation = listing.HasVariations
            ? BuildVariations(listing, lim, warnings, drop, out var skipReason)
            : BuildSingle(listing, lim, drop, out skipReason);
        if (variation is null) return new MassUploadSkip(id, skipReason!);
        // Không bao giờ xuất SP mà mọi dòng tồn 0 (kể cả khi lọc cắt hết dòng còn hàng).
        if (drop && variation.Rows.All(r => r.OutOfStock))
            return new MassUploadSkip(id, OutOfStockReason + ": sau khi lọc không còn dòng nào còn hàng");

        // Phân loại khớp danh sách chuẩn của ngành → ghi mã (GĐ8b). Đổi tại chỗ, sau luật cắt / chống trùng.
        var notes = new List<string>();
        var standard = variationStandard ?? VariationStandard.Default;
        if (variation.TierNames.Count > 0 && standard.Covers(listing.TopCategoryId))
        {
            var st = standard.Apply(listing.TopCategoryId, variation.TierNames, variation.OptionNames);
            notes.Add($"phân loại chuẩn: {st.Converted}/{st.Total} giá trị đổi sang mã");
        }

        // Ảnh qua resolver (mỗi khoá hỏi một lần).
        var cache = new Dictionary<string, ImageResolution>(StringComparer.Ordinal);
        ImageResolution Resolve(string key)
        {
            if (!cache.TryGetValue(key, out var r)) cache[key] = r = resolveImage(key);
            return r;
        }

        // Bảng size: phải Ready.
        var sizeChart = Resolve(defaults.SizeChartImageKey);
        if (sizeChart.State == ImageReadiness.Failed)
            return new MassUploadSkip(id, $"ảnh bảng size lỗi ({sizeChart.Reason}) — kiểm cấu hình ảnh bảng size");
        if (sizeChart.State != ImageReadiness.Ready) return new MassUploadSkip(id, $"ảnh chưa sẵn sàng: {defaults.SizeChartImageKey}");

        // Ảnh SP: Failed bỏ (ảnh sau lên thay), Pending trước khi đủ → Skip.
        var imageUrls = new List<string>();
        var taken = 0;
        foreach (var img in listing.Images)
        {
            if (imageUrls.Count == lim.MaxImages) break;
            taken++;
            var r = Resolve(img);
            if (r.State == ImageReadiness.Pending) return new MassUploadSkip(id, $"ảnh chưa sẵn sàng: {img}");
            if (r.State == ImageReadiness.Failed) warnings.Add($"ảnh {img} lỗi ({r.Reason}) → bỏ");
            else imageUrls.Add(r.Url!);
        }
        if (imageUrls.Count == 0) return new MassUploadSkip(id, "SP không còn ảnh dùng được (mọi ảnh đều lỗi)");
        if (taken < listing.Images.Count)
            warnings.Add($"ảnh SP {listing.Images.Count} → {lim.MaxImages} (bìa + {lim.MaxImages - 1})");

        // Ảnh lựa chọn: Pending → Skip; Failed → bỏ cả cột.
        List<string>? tier1Urls = null;
        if (variation.Tier1Images is { } tierImages)
        {
            var res = tierImages.Select(Resolve).ToList();
            var pending = tierImages.Where((_, i) => res[i].State == ImageReadiness.Pending).FirstOrDefault();
            if (pending is not null) return new MassUploadSkip(id, $"ảnh chưa sẵn sàng: {pending}");
            var failed = res.Count(r => r.State == ImageReadiness.Failed);
            if (failed == 0) tier1Urls = res.Select(r => r.Url!).ToList();
            else warnings.Add($"ảnh lựa chọn lỗi {failed}/{res.Count} → bỏ cột ảnh phân loại");
        }

        // Thuộc tính (chỉ bản nâng cao có cột + HiddenCatProps)
        var needsFix = new List<string>();
        var missing = new List<MissingAttributeValue>();
        var attributeCells = schema.Kind == TemplateKind.Advanced
            ? MapAttributes(listing, schema, dictionary, lim, warnings, needsFix, missing)
            : [];

        // Dòng
        var common = new Dictionary<string, MassUploadCell>(StringComparer.Ordinal)
        {
            [ColCategory] = MassUploadCell.Of(leaf),
            [ColName] = MassUploadCell.Of(name),
            [ColDescription] = MassUploadCell.Of(description),
            [ColParentSku] = MassUploadCell.Of(sku),
            [ColStock] = MassUploadCell.Of(defaults.StockPerVariation),
            [ColSizeChartImage] = MassUploadCell.Of(sizeChart.Url!),
            [ColCoverImage] = MassUploadCell.Of(imageUrls[0]),
            [ColWeight] = MassUploadCell.Of(defaults.WeightGrams),
            [ColLength] = MassUploadCell.Of(defaults.LengthCm),
            [ColWidth] = MassUploadCell.Of(defaults.WidthCm),
            [ColHeight] = MassUploadCell.Of(defaults.HeightCm),
        };
        // Bản mẫu thiếu cột kênh (shop không có 5004...) → bỏ qua im lặng, không để TemplateWriter ném "mã cột không có trong file mẫu".
        foreach (var channelCol in new[] { ColChannelNhanh, ColChannelCongKenh })
            if (schema.TryGetColumn(channelCol, out _)) common[channelCol] = MassUploadCell.Of(ChannelOnValue);
        for (var i = 1; i < imageUrls.Count; i++) common[ColImagePrefix + i] = MassUploadCell.Of(imageUrls[i]);
        foreach (var (code, value) in attributeCells) common[code] = MassUploadCell.Of(value);

        var rows = new List<IReadOnlyDictionary<string, MassUploadCell>>();
        foreach (var r in variation.Rows)
        {
            var row = new Dictionary<string, MassUploadCell>(common, StringComparer.Ordinal)
            {
                [ColPrice] = MassUploadCell.Of(r.Price),
            };
            if (r.OutOfStock) row[ColStock] = MassUploadCell.Of(0);
            if (variation.TierNames.Count > 0)
            {
                row[ColVariationGroup] = MassUploadCell.Of(sku);
                row[ColTier1Name] = MassUploadCell.Of(variation.TierNames[0]);
                row[ColTier1Option] = MassUploadCell.Of(variation.OptionNames[0][r.Options[0]]);
                if (tier1Urls is { } ti) row[ColTier1Image] = MassUploadCell.Of(ti[r.Options[0]]);
                if (variation.TierNames.Count > 1)
                {
                    row[ColTier2Name] = MassUploadCell.Of(variation.TierNames[1]);
                    row[ColTier2Option] = MassUploadCell.Of(variation.OptionNames[1][r.Options[1]]);
                }
            }
            rows.Add(row);
        }

        return new MassUploadProduct(id, listing.TopCategoryId, leaf, rows, warnings, needsFix, missing, notes,
            ParentSku: string.IsNullOrWhiteSpace(parentSku) ? null : sku);
    }

    /// <summary>Giá trị mặc định ngoài khoảng Shopee nhận là lỗi cấu hình của cả lượt → NÉM.</summary>
    private static void ValidateDefaults(MassUploadDefaults d)
    {
        if (string.IsNullOrWhiteSpace(d.SizeChartImageKey))
            throw new ArgumentException("Chưa có ảnh bảng size (MassUploadDefaults.SizeChartImageKey)", nameof(d));
        if (d.WeightGrams <= 0)
            throw new ArgumentException($"Cân nặng mặc định phải > 0 g (đang {d.WeightGrams})", nameof(d));
        if (d.StockPerVariation is < 0 or > 999_999)
            throw new ArgumentException($"Tồn kho mỗi phân loại phải trong 0–999.999 (đang {d.StockPerVariation})", nameof(d));
        if (d.LengthCm < 0 || d.WidthCm < 0 || d.HeightCm < 0)
            throw new ArgumentException($"Kích thước không được âm ({d.LengthCm}×{d.WidthCm}×{d.HeightCm} cm)", nameof(d));
    }

    // ── Mô tả ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static string? BuildDescription(ShopeeListing listing, string title, TemplateSchema schema,
        AttributeDictionary dictionary, MassUploadLimits lim, List<string> warnings)
    {
        var desc = MassUploadText.Clean(listing.Description).Trim();
        if (desc.Length < lim.MinDescriptionLength)
        {
            var before = desc.Length;
            var extras = new List<string> { title };
            extras.AddRange(listing.Attributes
                .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.Value))
                .Select(a => MassUploadText.Clean($"{AttributeLabel(schema, a)}: {AttributeText(dictionary, a)}")));
            var sb = new StringBuilder(desc);
            foreach (var e in extras)
            {
                if (sb.Length >= lim.MinDescriptionLength) break;
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(e);
            }
            desc = sb.ToString().Trim();
            if (desc.Length < lim.MinDescriptionLength) return null;
            warnings.Add($"mô tả {before} ký tự → thêm tên + thuộc tính → {desc.Length}");
        }
        if (desc.Length > lim.MaxDescriptionLength)
        {
            var before = desc.Length;
            var cut = desc[..lim.MaxDescriptionLength];
            var nl = cut.LastIndexOf('\n');
            var sp = cut.LastIndexOf(' ');
            cut = nl >= lim.MinDescriptionLength ? cut[..nl]
                : sp >= lim.MinDescriptionLength ? cut[..sp]
                : HardCut(desc, lim.MaxDescriptionLength);
            desc = cut.TrimEnd();
            warnings.Add($"mô tả {before} ký tự → cắt ở ranh giới đoạn còn {desc.Length}");
        }
        return desc;
    }

    /// <summary>Tên thuộc tính cho dòng bù mô tả: tên cột tiếng Việt (dòng 3 của bản mẫu) nếu bản mẫu có cột đó, không thì
    /// tên EN của JSON.</summary>
    private static string AttributeLabel(TemplateSchema schema, ListingAttribute a) =>
        schema.TryGetColumn(TemplateColumn.AttributePrefix + a.Id.ToString(CultureInfo.InvariantCulture), out var col)
        && !string.IsNullOrWhiteSpace(col.Title)
            ? col.Title
            : a.Name.Trim();

    /// <summary>Giá trị thuộc tính cho dòng bù mô tả: một giá trị có val_id → tên VN theo value_id (như cột thuộc tính); không thì dịch
    /// qua từ điển (cả chuỗi, không thì từng phần ", "), phần chưa dịch giữ EN.</summary>
    private static string AttributeText(AttributeDictionary dictionary, ListingAttribute a)
    {
        var whole = a.Value.Trim();
        if (SplitParts(whole).Count <= 1 && dictionary.TryTranslateById(a.Id, a.ValId, out var byId)) return MassUploadText.Clean(byId);
        if (dictionary.TryTranslate(a.Id, whole, out var all)) return all;
        return string.Join(", ", SplitParts(whole).Select(p => dictionary.TryTranslate(a.Id, p, out var vn) ? vn : p));
    }

    // ── Phân loại ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Kế hoạch phân loại đã cắt. <see cref="Rows"/>: chỉ số lựa chọn (đã đánh lại) theo từng nhóm + giá + cờ hết hàng
    /// (true = ghi tồn kho 0 thay vì tồn mặc định; chỉ có khi bật bỏ hết hàng và tổ hợp lẻ hết ở SP 2 nhóm).
    /// <see cref="Tier1Images"/>: id ảnh gốc theo lựa chọn nhóm 1, null = không ghi cột ảnh phân loại.</summary>
    private sealed record VariationPlan(
        List<string> TierNames, List<List<string>> OptionNames, List<string>? Tier1Images,
        List<(int[] Options, long Price, bool OutOfStock)> Rows);

    private static VariationPlan? BuildSingle(ShopeeListing listing, MassUploadLimits lim, bool dropOutOfStock,
        out string? skipReason)
    {
        skipReason = null;
        if (listing.Models.Count == 0) { skipReason = "SP không có model"; return null; }
        if (dropOutOfStock && listing.Models[0].HasStock == false) { skipReason = OutOfStockReason; return null; }
        var price = listing.Models[0].Price;
        if (price < lim.MinPrice || price > lim.MaxPrice)
        {
            skipReason = $"giá {price} ngoài khoảng {lim.MinPrice}–{lim.MaxPrice}";
            return null;
        }
        return new VariationPlan([], [], null, [([], price, false)]);
    }

    private const string NoValidModelReason = "không còn model hợp lệ sau khi lọc phân loại / giá";
    private const string AllZeroStockReason = OutOfStockReason + ": sau khi lọc không còn dòng nào còn hàng";

    /// <summary>Một lượt dựng kế hoạch (bước 1–4b): <see cref="Keep"/> = lựa chọn còn lại theo nhóm, <see cref="Selected"/> = model còn
    /// lại (ma trận đủ), <see cref="Warnings"/> của riêng lượt này; <see cref="SkipReason"/> khác null = lượt không dựng được.</summary>
    private sealed record PlanRun(List<List<int>> Keep, List<(int[] Tier, long Price, bool OutOfStock)> Selected,
        List<string> Warnings, string? SkipReason);

    private static VariationPlan? BuildVariations(ShopeeListing listing, MassUploadLimits lim, List<string> warnings,
        bool dropOutOfStock, out string? skipReason)
    {
        skipReason = null;
        if (dropOutOfStock && listing.Models.Count > 0 && listing.Models.All(m => m.HasStock == false))
        {
            skipReason = OutOfStockReason;
            return null;
        }
        var tiers = listing.Tiers;
        if (tiers.Count > 2)
        {
            skipReason = $"SP có {tiers.Count} nhóm phân loại (Shopee nhận tối đa 2)";
            return null;
        }

        // Bước 1–4b. Tắt: một lượt, y như cũ. Bật: tìm điểm bất động (xem SolveOutOfStock).
        PlanRun run;
        if (!dropOutOfStock)
        {
            run = RunPlan(listing, lim, false, []);
            if (run.SkipReason is not null) { skipReason = run.SkipReason; return null; }
            warnings.AddRange(run.Warnings);
        }
        else
        {
            var solved = SolveOutOfStock(listing, lim, out skipReason);
            if (solved is null) return null;
            run = solved.Value.Run;
            warnings.AddRange(run.Warnings);
            warnings.AddRange(solved.Value.Notes);
        }
        var keep = run.Keep;
        var selected = run.Selected;

        // Đánh lại chỉ số theo lựa chọn còn lại (giữ thứ tự gốc → giá / ảnh / tên đi đúng chỉ số).
        var remap = keep.Select(k => k.Select((orig, idx) => (orig, idx)).ToDictionary(x => x.orig, x => x.idx)).ToList();

        // 5. Tên nhóm ≤ 14, lựa chọn ≤ 20, trùng sau cắt thêm hậu tố.
        var tierNames = UniqueCut(tiers.Select(t => t.Name), lim.MaxTierNameLength, "Phân loại", warnings, "tên nhóm");
        var optionNames = keep.Select((idxs, k) =>
                UniqueCut(idxs.Select(x => tiers[k].Options[x]), lim.MaxOptionLength, "-", warnings, $"lựa chọn nhóm {k + 1}"))
            .ToList();

        // 6. Ảnh lựa chọn (chỉ nhóm 1): đủ cho mọi lựa chọn còn lại mới ghi.
        var images = keep[0].Select(x => tiers[0].Images[x]).ToList();
        List<string>? tier1Images = null;
        if (images.All(x => !string.IsNullOrWhiteSpace(x))) tier1Images = images.Select(x => x!).ToList();
        else warnings.Add($"ảnh lựa chọn thiếu {images.Count(string.IsNullOrWhiteSpace)}/{images.Count} → bỏ cột ảnh phân loại");

        var rows = selected
            .Select(s => (Options: s.Tier.Select((x, k) => remap[k][x]).ToArray(), s.Price, s.OutOfStock))
            .OrderBy(r => r.Options.Length > 0 ? r.Options[0] : 0).ThenBy(r => r.Options.Length > 1 ? r.Options[1] : 0)
            .ToList();
        var zeroStock = rows.Count(r => r.OutOfStock);
        if (zeroStock > 0) warnings.Add($"{zeroStock} tổ hợp hết hàng → ghi tồn kho 0");
        return new VariationPlan(tierNames, optionNames, tier1Images, rows);
    }

    /// <summary>
    /// Khi bật bỏ hết hàng: coi bước 1–4b (<see cref="RunPlan"/>) là hàm "dựng kế hoạch từ tập lựa chọn bị loại E" rồi lặp tới điểm bất
    /// động. E₀ = lựa chọn hết sạch trên dữ liệu gốc sau khi bỏ model giá ngoài khoảng (model giá ngoài khoảng không tính là còn hàng).
    /// Mỗi vòng chạy cả pipeline (cắt trần → chống trùng → lọc giá → cụm tỉ lệ → bước 4 → ma trận) trên dữ liệu đã bỏ E; kết quả còn lựa
    /// chọn mà mọi dòng tồn 0 thì thêm vào E rồi chạy lại TỪ ĐẦU (để cắt trần / cụm giá tính lại). E chỉ tăng nên dừng, vẫn có trần số
    /// vòng. Khi bật, cụm tỉ lệ giá (<see cref="RunPlan"/>) và ma trận 2 nhóm (<see cref="CompleteMatrix"/>) đều chọn theo số dòng CÒN
    /// hàng của kết quả cuối. Null = bỏ SP (<paramref name="skipReason"/>).
    /// </summary>
    private static (PlanRun Run, List<string> Notes)? SolveOutOfStock(ShopeeListing listing, MassUploadLimits lim, out string? skipReason)
    {
        skipReason = null;
        var tiers = listing.Tiers;
        var valid = ValidModels(listing);
        var alive = valid.Where(m => m.Price >= lim.MinPrice && m.Price <= lim.MaxPrice).ToList();
        var excluded = DropDeadOptions(tiers.Count, ref alive);
        var maxRounds = tiers.Sum(t => t.Options.Count) + 1;

        PlanRun? best = null;
        for (var round = 0; best is null; round++)
        {
            if (round > maxRounds)
            {
                skipReason = $"không chốt được lựa chọn hết hàng sau {maxRounds} vòng";
                return null;
            }
            var run = RunPlan(listing, lim, true, excluded.ToHashSet());
            if (run.SkipReason is not null)
            {
                skipReason = excluded.Count > 0 && run.SkipReason == NoValidModelReason ? AllZeroStockReason : run.SkipReason;
                return null;
            }
            if (FindDeadOptions(tiers.Count, run.Selected) is { Count: > 0 } dead) excluded.AddRange(dead);
            else best = run;
        }

        // Lựa chọn bỏ vì hết hàng: ghi riêng "hết hàng thật" (mọi model hết) và "còn hàng nhưng model còn hàng bị lọc".
        var notes = new List<string>();
        var soldOut = excluded.Where(d => valid.Where(m => m.Tier[d.Tier] == d.Option).All(m => m.OutOfStock)).ToList();
        var filtered = excluded.Except(soldOut).ToList();
        if (soldOut.Count > 0)
            notes.Add(tiers.Count == 1
                ? $"bỏ {soldOut.Count} phân loại hết hàng (lúc cào)"
                : $"bỏ {soldOut.Count} lựa chọn hết hàng ({DescribeOptions(tiers, soldOut)})");
        if (filtered.Count > 0)
            notes.Add($"bỏ {filtered.Count} lựa chọn còn hàng nhưng model còn hàng bị lọc (giá ngoài khoảng / tỉ lệ giá / cắt trần / ma trận), "
                      + $"chỉ còn model hết hàng ({DescribeOptions(tiers, filtered)})");
        return (best, notes);
    }

    private static string DescribeOptions(IReadOnlyList<ListingTier> tiers, List<(int Tier, int Option)> options) =>
        tiers.Count == 1
            ? string.Join(", ", options.OrderBy(d => d.Option).Select(d => tiers[0].Options[d.Option]))
            : string.Join("; ", options.GroupBy(d => d.Tier).OrderBy(g => g.Key).Select(g =>
                $"nhóm {g.Key + 1}: " + string.Join(", ", g.OrderBy(d => d.Option).Select(d => tiers[g.Key].Options[d.Option]))));

    /// <summary>Model có đúng số nhóm và chỉ số lựa chọn hợp lệ; <c>OutOfStock</c> = <c>has_stock == false</c>.</summary>
    private static List<(int[] Tier, long Price, bool OutOfStock)> ValidModels(ShopeeListing listing) =>
        listing.Models
            .Where(m => m.TierIndex.Count == listing.Tiers.Count
                        && m.TierIndex.Select((x, k) => x >= 0 && x < listing.Tiers[k].Options.Count).All(ok => ok))
            .Select(m => (Tier: m.TierIndex.ToArray(), m.Price, OutOfStock: m.HasStock == false))
            .ToList();

    /// <summary>Bước 1–4b dựng kế hoạch phân loại, bỏ sẵn các lựa chọn trong <paramref name="excluded"/> (nhóm, chỉ số lựa chọn gốc; rỗng
    /// khi tắt bỏ hết hàng = đúng quy trình cũ). Model của lựa chọn đã loại bị bỏ im lặng (đã tính trong ghi chú "hết hàng" của
    /// <see cref="SolveOutOfStock"/>), không đếm vào "lựa chọn đã cắt".</summary>
    private static PlanRun RunPlan(ShopeeListing listing, MassUploadLimits lim, bool dropOutOfStock,
        HashSet<(int Tier, int Option)> excluded)
    {
        var tiers = listing.Tiers;
        var warnings = new List<string>();
        PlanRun Fail(string reason) => new([], [], warnings, reason);

        // 1. Số lựa chọn: mỗi nhóm ≤ MaxOptionsPerTier; 2 nhóm: bớt cuối nhóm 2 rồi nhóm 1 tới khi tích ≤ trần.
        var keep = tiers.Select((t, k) => Enumerable.Range(0, t.Options.Count).Where(x => !excluded.Contains((k, x))).ToList()).ToList();
        for (var k = 0; k < keep.Count; k++)
            if (keep[k].Count > lim.MaxOptionsPerTier)
            {
                warnings.Add($"nhóm {k + 1} \"{tiers[k].Name}\": {keep[k].Count} lựa chọn → {lim.MaxOptionsPerTier}");
                keep[k] = keep[k].Take(lim.MaxOptionsPerTier).ToList();
            }
        if (keep.Count == 2 && keep[0].Count * keep[1].Count > lim.MaxCombinationsTwoTiers)
        {
            var (a, b) = (keep[0].Count, keep[1].Count);
            while (keep[0].Count * keep[1].Count > lim.MaxCombinationsTwoTiers)
            {
                var k = keep[1].Count > 1 ? 1 : 0;
                keep[k].RemoveAt(keep[k].Count - 1);
            }
            warnings.Add($"2 nhóm {a}×{b} = {a * b} tổ hợp → {keep[0].Count}×{keep[1].Count}");
        }

        // 2. Model: bỏ model trỏ lựa chọn đã bỏ / chỉ số hỏng / trùng tổ hợp; bỏ giá ngoài khoảng.
        var keepSets = keep.Select(k => k.ToHashSet()).ToList();
        var pending = new List<(int[] Tier, long Price, bool OutOfStock)>();
        var pendingAt = new Dictionary<string, int>(StringComparer.Ordinal);
        int droppedByCut = 0, droppedByPrice = 0, droppedDuplicate = 0;
        foreach (var m in listing.Models)
        {
            var ti = m.TierIndex.ToArray();
            if (ti.Length != tiers.Count || ti.Where((x, k) => !keepSets[k].Contains(x)).Any())
            {
                if (ti.Length == tiers.Count && ti.Where((x, k) => excluded.Contains((k, x))).Any()) continue;
                droppedByCut++;
                continue;
            }
            // Hết hàng lúc cào (khi bật): giữ dòng, ghi tồn 0 — ma trận 2 nhóm phải đủ tổ hợp. Lựa chọn hết cả hàng / cột bị loại ở SolveOutOfStock.
            var outOfStock = dropOutOfStock && m.HasStock == false;
            if (pendingAt.TryGetValue(string.Join(",", ti), out var at))
            {
                droppedDuplicate++;
                // Trùng tổ hợp: giữ model đầu; riêng khi bật bỏ hết hàng thì model còn hàng (giá trong khoảng) thay model hết đã giữ.
                if (pending[at].OutOfStock && !outOfStock && m.Price >= lim.MinPrice && m.Price <= lim.MaxPrice)
                    pending[at] = (ti, m.Price, false);
                continue;
            }
            pendingAt[string.Join(",", ti)] = pending.Count;
            pending.Add((ti, m.Price, outOfStock));
        }
        var selected = new List<(int[] Tier, long Price, bool OutOfStock)>();
        foreach (var s in pending)
        {
            if (s.Price < lim.MinPrice || s.Price > lim.MaxPrice) droppedByPrice++;
            else selected.Add(s);
        }
        if (droppedByCut > 0) warnings.Add($"bỏ {droppedByCut} model thuộc lựa chọn đã cắt");
        if (droppedDuplicate > 0)
            warnings.Add($"bỏ {droppedDuplicate} model trùng tổ hợp phân loại ("
                         + (dropOutOfStock ? "giữ model còn hàng, rồi model đầu)" : "giữ model đầu)"));
        if (droppedByPrice > 0) warnings.Add($"bỏ {droppedByPrice} model giá ngoài khoảng {lim.MinPrice}–{lim.MaxPrice}");

        // 3. Tỉ lệ đắt / rẻ: giữ cụm lớn nhất [p, p × trần] (hoà thì cụm rẻ hơn).
        if (selected.Count > 0)
        {
            var prices = selected.Select(s => s.Price).OrderBy(p => p).ToList();
            if (prices[^1] > prices[0] * lim.MaxPriceRatio)
            {
                if (dropOutOfStock)
                {
                    // Bật bỏ hết hàng: thử MỌI mốc dưới (mọi giá), dựng nốt bước 4 / 4b cho từng cụm rồi giữ cụm cho nhiều dòng CÒN hàng
                    // nhất (hoà → nhiều dòng hơn → mốc rẻ hơn). Chấm theo kết quả cuối vì ma trận đủ tổ hợp có thể làm cụm "nhiều model
                    // còn hàng" ra ít dòng hơn cụm khác.
                    (string[] Warnings, List<List<int>> Keep, List<(int[] Tier, long Price, bool OutOfStock)> Selected)? bestCluster = null;
                    (int, int) bestScore = (0, 0);
                    string? lastFail = null;
                    foreach (var lo in prices.Distinct())
                    {
                        var inCluster = selected.Where(s => s.Price >= lo && s.Price <= lo * lim.MaxPriceRatio).ToList();
                        var candidateWarnings = new List<string>
                        {
                            $"giá đắt/rẻ {prices[^1]}/{prices[0]} > {lim.MaxPriceRatio}: giữ cụm {lo}–{lo * lim.MaxPriceRatio}, bỏ {selected.Count - inCluster.Count} model",
                        };
                        var done = CompleteSelection(tiers, keep, inCluster, candidateWarnings, true, out var failReason);
                        if (done is null) { lastFail = failReason; continue; }
                        var score = (done.Value.Selected.Count(s => !s.OutOfStock), done.Value.Selected.Count);
                        if (score.Item1 > 0 && score.CompareTo(bestScore) > 0)
                            (bestScore, bestCluster) = (score, (candidateWarnings.ToArray(), done.Value.Keep, done.Value.Selected));
                    }
                    if (bestCluster is null) return Fail(lastFail ?? AllZeroStockReason);
                    warnings.AddRange(bestCluster.Value.Warnings);
                    return new PlanRun(bestCluster.Value.Keep, bestCluster.Value.Selected, warnings, null);
                }
                long bestLo = prices[0];
                var bestCount = 0;
                foreach (var lo in prices.Distinct())
                {
                    var n = prices.Count(p => p >= lo && p <= lo * lim.MaxPriceRatio);
                    if (n > bestCount) (bestCount, bestLo) = (n, lo);
                }
                var before = selected.Count;
                selected = selected.Where(s => s.Price >= bestLo && s.Price <= bestLo * lim.MaxPriceRatio).ToList();
                warnings.Add($"giá đắt/rẻ {prices[^1]}/{prices[0]} > {lim.MaxPriceRatio}: giữ cụm {bestLo}–{bestLo * lim.MaxPriceRatio}, bỏ {before - selected.Count} model");
            }
        }
        if (selected.Count == 0) return Fail(NoValidModelReason);

        var finished = CompleteSelection(tiers, keep, selected, warnings, dropOutOfStock, out var matrixFail);
        return finished is null ? Fail(matrixFail!) : new PlanRun(finished.Value.Keep, finished.Value.Selected, warnings, null);
    }

    /// <summary>Bước 4 + 4b trên một tập model đã lọc giá: bỏ lựa chọn không còn model, rồi (2 nhóm) dựng ma trận đủ tổ hợp.
    /// <paramref name="keepIn"/> không bị sửa. Null = không dựng được ma trận (<paramref name="failReason"/>).</summary>
    private static (List<List<int>> Keep, List<(int[] Tier, long Price, bool OutOfStock)> Selected)? CompleteSelection(
        IReadOnlyList<ListingTier> tiers, List<List<int>> keepIn, List<(int[] Tier, long Price, bool OutOfStock)> selected,
        List<string> warnings, bool maximizeSellable, out string? failReason)
    {
        failReason = null;
        var keep = keepIn.Select(k => k.ToList()).ToList();

        // 4. Lựa chọn không còn model thì bỏ.
        for (var k = 0; k < keep.Count; k++)
        {
            var used = selected.Select(s => s.Tier[k]).ToHashSet();
            var removed = keep[k].Where(x => !used.Contains(x)).ToList();
            if (removed.Count > 0)
            {
                warnings.Add($"nhóm {k + 1}: bỏ {removed.Count} lựa chọn không còn model ("
                             + string.Join(", ", removed.Select(x => tiers[k].Options[x])) + ")");
                keep[k] = keep[k].Where(used.Contains).ToList();
            }
        }

        // 4b. 2 nhóm: ma trận phải ĐỦ — mỗi tổ hợp còn lại đều có model (Shopee không nhận tổ hợp trống).
        if (keep.Count == 2 && !CompleteMatrix(tiers, keep, selected, warnings, maximizeSellable))
        {
            failReason = "không dựng được ma trận 2 nhóm phân loại đủ tổ hợp";
            return null;
        }
        if (keep.Count == 2)
        {
            var sets = keep.Select(k => k.ToHashSet()).ToList();
            selected = selected.Where(s => sets[0].Contains(s.Tier[0]) && sets[1].Contains(s.Tier[1])).ToList();
        }
        return (keep, selected);
    }

    /// <summary>Lựa chọn hết hàng: mọi model của nó (còn lại sau khi bỏ lựa chọn hết hàng khác) đều <c>OutOfStock</c>. Bỏ lựa chọn
    /// + model của nó khỏi <paramref name="models"/>, lặp tới ổn định (bỏ một lựa chọn có thể làm lựa chọn nhóm kia hết sạch). Trả
    /// các lựa chọn đã bỏ (nhóm, chỉ số lựa chọn gốc).</summary>
    private static List<(int Tier, int Option)> DropDeadOptions(int tierCount,
        ref List<(int[] Tier, long Price, bool OutOfStock)> models)
    {
        var dead = new List<(int Tier, int Option)>();
        while (true)
        {
            var round = FindDeadOptions(tierCount, models);
            if (round.Count == 0) return dead;
            dead.AddRange(round);
            var snapshot = round;
            models = models.Where(s => !snapshot.Any(d => s.Tier[d.Tier] == d.Option)).ToList();
        }
    }

    private static List<(int Tier, int Option)> FindDeadOptions(int tierCount,
        List<(int[] Tier, long Price, bool OutOfStock)> models)
    {
        var dead = new List<(int Tier, int Option)>();
        for (var k = 0; k < tierCount; k++)
            foreach (var g in models.GroupBy(s => s.Tier[k]).OrderBy(g => g.Key))
                if (g.All(s => s.OutOfStock)) dead.Add((k, g.Key));
        return dead;
    }

    /// <summary>
    /// Ma trận 2 nhóm đủ tổ hợp. Sửa <paramref name="keep"/> tại chỗ; false = không còn ma trận nào (SP bị bỏ). Tắt (mặc định):
    /// <see cref="GreedyMatrix"/> y như cũ. Bật (<paramref name="maximizeSellable"/>, bỏ hết hàng): vẫn chạy cách cũ làm mốc, rồi tìm
    /// ma trận đủ tổ hợp có NHIỀU Ô CÒN HÀNG nhất (hoà → nhiều dòng hơn sau khi bỏ lựa chọn toàn hết); chỉ đổi khi tốt hơn hẳn mốc.
    /// Duyệt mọi tập con của nhóm nhỏ, nhóm lớn lấy các lựa chọn có đủ ô với cả tập con đó — tối ưu thật, không tham lam. Với trần mặc
    /// định (tích hai nhóm ≤ 50) nhóm nhỏ chỉ ≤ 7 lựa chọn (≤ 128 tập); trần duyệt là 12 lựa chọn (4.096 tập) để vẫn đúng nếu giới hạn
    /// đổi — nhóm nhỏ quá 12 thì giữ kết quả cách cũ.
    /// </summary>
    private static bool CompleteMatrix(IReadOnlyList<ListingTier> tiers, List<List<int>> keep,
        List<(int[] Tier, long Price, bool OutOfStock)> selected, List<string> warnings, bool maximizeSellable)
    {
        var present = selected.Select(s => (s.Tier[0], s.Tier[1])).ToHashSet();
        if (!maximizeSellable) return GreedyMatrix(tiers, keep, present, warnings);

        var cells = selected.ToDictionary(s => (s.Tier[0], s.Tier[1]), s => s.OutOfStock);
        var greedyKeep = keep.Select(k => k.ToList()).ToList();
        var greedyWarnings = new List<string>();
        var greedyOk = GreedyMatrix(tiers, greedyKeep, present, greedyWarnings);
        var greedyScore = greedyOk ? ScoreMatrix(greedyKeep[0], greedyKeep[1], cells) : (-1, -1);

        var small = keep[0].Count <= keep[1].Count ? 0 : 1;
        var bestScore = greedyScore;
        List<int>? bestSmall = null, bestLarge = null;
        if (keep[small].Count <= 12)
            for (var mask = 1; mask < 1 << keep[small].Count; mask++)
            {
                var chosen = keep[small].Where((_, i) => (mask >> i & 1) == 1).ToList();
                var large = keep[1 - small].Where(y => chosen.All(x => present.Contains(small == 0 ? (x, y) : (y, x)))).ToList();
                if (large.Count == 0) continue;
                var score = small == 0 ? ScoreMatrix(chosen, large, cells) : ScoreMatrix(large, chosen, cells);
                if (score.CompareTo(bestScore) > 0) (bestScore, bestSmall, bestLarge) = (score, chosen, large);
            }

        if (bestSmall is null)
        {
            if (!greedyOk) return false;
            (keep[0], keep[1]) = (greedyKeep[0], greedyKeep[1]);
            warnings.AddRange(greedyWarnings);
            return true;
        }
        var newKeep = new List<List<int>> { small == 0 ? bestSmall : bestLarge!, small == 0 ? bestLarge! : bestSmall };
        for (var k = 0; k < 2; k++)
        {
            foreach (var x in keep[k].Where(x => !newKeep[k].Contains(x)))
                warnings.Add($"nhóm {k + 1}: bỏ lựa chọn \"{tiers[k].Options[x]}\" để ma trận đủ tổ hợp mà còn nhiều dòng còn hàng nhất");
            keep[k] = newKeep[k];
        }
        return true;
    }

    /// <summary>Điểm một ma trận chữ nhật <paramref name="rows"/> × <paramref name="cols"/> (đã đủ ô): (số ô còn hàng, số dòng còn lại sau
    /// khi bỏ hàng / cột toàn hết hàng).</summary>
    private static (int Sellable, int Rows) ScoreMatrix(List<int> rows, List<int> cols, Dictionary<(int, int), bool> cells)
    {
        int sellable = 0;
        HashSet<int> aliveRows = [], aliveCols = [];
        foreach (var r in rows)
            foreach (var c in cols)
                if (cells.TryGetValue((r, c), out var outOfStock) && !outOfStock)
                {
                    sellable++;
                    aliveRows.Add(r);
                    aliveCols.Add(c);
                }
        return (sellable, aliveRows.Count * aliveCols.Count);
    }

    /// <summary>
    /// Cách cũ: bỏ lựa chọn cho tới khi mọi tổ hợp (nhóm 1 × nhóm 2) còn lại đều có model. Thử bỏ ở nhóm 2 trước: mỗi lần bỏ lựa
    /// chọn thiếu nhiều ô nhất (hoà thì cái cuối). Bỏ nhóm 2 về 0 thì quay lại, làm tương tự với nhóm 1.
    /// </summary>
    private static bool GreedyMatrix(IReadOnlyList<ListingTier> tiers, List<List<int>> keep, HashSet<(int, int)> present,
        List<string> warnings)
    {
        foreach (var drop in new[] { 1, 0 })
        {
            var other = 1 - drop;
            var trial = keep[drop].ToList();
            var removed = new List<(int Option, int Missing)>();
            while (trial.Count > 0)
            {
                int best = -1, bestMissing = 0;
                foreach (var x in trial)
                {
                    var missing = keep[other].Count(y => !present.Contains(drop == 1 ? (y, x) : (x, y)));
                    if (missing > 0 && missing >= bestMissing) (best, bestMissing) = (x, missing); // hoà → cái sau
                }
                if (best < 0) break;
                trial.Remove(best);
                removed.Add((best, bestMissing));
            }
            if (trial.Count == 0) continue; // nhóm này về 0 → thử nhóm kia
            keep[drop] = trial;
            foreach (var (option, missing) in removed)
                warnings.Add($"nhóm {drop + 1}: bỏ lựa chọn \"{tiers[drop].Options[option]}\" vì thiếu {missing} tổ hợp có model");
            return true;
        }
        return false;
    }

    // ── Thuộc tính ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, string> MapAttributes(ShopeeListing listing, TemplateSchema schema,
        AttributeDictionary dictionary, MassUploadLimits lim, List<string> warnings, List<string> needsFix,
        List<MissingAttributeValue> missing)
    {
        var cells = new Dictionary<string, string>(StringComparer.Ordinal);
        var leaf = listing.LeafCategoryId;
        foreach (var col in schema.Columns)
        {
            if (col.AttributeId is not long attrId) continue;
            var req = schema.GetRequirement(leaf, col.Code);
            if (req is not (AttributeRequirement.Mandatory or AttributeRequirement.Optional)) continue;
            var mandatory = req == AttributeRequirement.Mandatory;
            var label = $"{attrId} \"{col.Title}\"";

            var src = listing.Attributes.FirstOrDefault(a => a.Id == attrId && !string.IsNullOrWhiteSpace(a.Value));
            if (src is null)
            {
                if (mandatory) needsFix.Add($"thiếu thuộc tính bắt buộc {label}: JSON không có");
                continue;
            }

            var allowed = schema.GetListValues(leaf, col.Code);
            var isList = allowed.Count > 0 || col.InputKind == AttributeInputKind.List;
            var maxValues = !isList && col.MultiValue ? lim.MaxAttributeValues : 1;
            var whole = MassUploadText.Clean(src.Value).Trim();

            // Giá trị của mẫu cho ngành lá này: danh sách hợp lệ (HiddenAttr), không có thì danh sách của sheet "Ánh xạ giá trị thuộc
            // tính" (hợp lệ / đề xuất). Raw (đã là tiếng Việt khi cào bằng Shopee tiếng Việt) khớp THẲNG một giá trị → ghi đúng chuỗi
            // của mẫu, trước mọi bước dịch. Chỉ khớp đúng (bỏ hoa thường, NFC, khoảng trắng thừa) — không khớp gần đúng.
            var candidates = allowed.Count > 0 ? allowed : schema.GetMappedValues(leaf, col.Code);
            string? Direct(string part)
            {
                var key = AttributeKey(part);
                return key.Length == 0 ? null : candidates.FirstOrDefault(v => AttributeKey(v) == key);
            }

            // Bản dịch từ điển → giá trị ghi ra. Kiểu danh sách: chỉ nhận giá trị có trong HiddenAttr, ghi đúng chuỗi của mẫu.
            // Tùy chỉnh: cặp gõ tay / luật mẫu ghi thẳng. Tên VN lấy từ file sinh (get_attribute_tree) theo CHỮ EN có thể là rác hoặc
            // khác nghĩa với giá trị của ngành này nên CHỈ nhận khi nằm trong danh sách ánh xạ của mẫu (không có → chưa giải được).
            // Theo VAL_ID thì giá trị đúng là cái Shopee gắn cho value_id đó: nhận luôn, nằm trong danh sách ánh xạ thì ghi đúng chuỗi
            // của mẫu, không thì ghi chính tên VN đã làm sạch.
            string? Accept(string vietnamese, bool fromTree, bool byValId = false)
            {
                var cleaned = MassUploadText.Clean(vietnamese);
                var key = AttributeKey(cleaned);
                if (key.Length == 0) return isList || fromTree ? null : cleaned;
                if (isList) return allowed.FirstOrDefault(v => AttributeKey(v) == key);
                if (!fromTree) return cleaned;
                return candidates.FirstOrDefault(v => AttributeKey(v) == key) ?? (byValId ? cleaned : null);
            }

            // Dịch theo chữ EN của từ điển. Kiểu danh sách nhận thêm chính chữ EN nếu Shopee dùng y vậy.
            string? ResolveEn(string part)
            {
                var translated = dictionary.TryTranslate(attrId, part, out var vn, out var fromTree) ? Accept(vn, fromTree) : null;
                if (!isList) return translated;
                var key = AttributeKey(part);
                return translated ?? (key.Length == 0 ? null : allowed.FirstOrDefault(v => AttributeKey(v) == key));
            }

            // Tra theo val_id (trùng value_id của cây thuộc tính): chính xác hơn chữ EN vì Hub và Shopee có thể gọi cùng giá trị
            // bằng chữ khác nhau ("China" / "Mainland China").
            string? ResolveById() =>
                src.ValId != 0 && dictionary.TryTranslateById(attrId, src.ValId, out var vn, out var fromTree) ? Accept(vn, fromTree, byValId: true) : null;

            string? Resolve(string part) => Direct(part) ?? ResolveEn(part);

            // Giá trị MỘT phần có val_id (chọn từ danh sách Shopee): khớp thẳng mẫu → val_id → dịch chữ EN. Giá trị nhiều phần thì
            // val_id chỉ ứng với phần đầu ("Lace, Linen" → 1248 = Ren) nên không dùng ở đây (xem bên dưới).
            var parts = SplitParts(whole);
            var byIdFirst = parts.Count <= 1 && src.ValId != 0;
            string? ResolveWhole() => byIdFirst ? Direct(whole) ?? ResolveById() ?? ResolveEn(whole) : Resolve(whole);

            // Cả chuỗi giải được → 1 giá trị. Không thì tách ", " — nhưng CHỈ dùng các phần khi MỌI phần đều giải được
            // (dấu phẩy có thể là một phần của giá trị: địa chỉ "Số 10, Đường ABC, Hà Nội").
            var values = new List<string>();
            var unresolved = new List<string>();
            var others = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // giá trị nguồn là "Others" → xếp cuối khi phải cắt
            if (ResolveWhole() is { } single) values.Add(single);
            else
            {
                var resolved = parts.Select(Resolve).ToList();
                void AddResolved()
                {
                    for (var i = 0; i < parts.Count; i++)
                    {
                        if (resolved[i] is not { } r) continue;
                        values.Add(r);
                        if (string.Equals(parts[i], "Others", StringComparison.OrdinalIgnoreCase)) others.Add(r);
                    }
                }
                if (parts.Count > 1 && resolved.All(r => r is not null)) AddResolved();
                // Nhiều phần mà KHÔNG phần nào tự giải được: val_id (ứng với phần đầu) là chỗ dựa duy nhất.
                else if (parts.Count > 1 && resolved.All(r => r is null) && ResolveById() is { } byId)
                {
                    values.Add(byId);
                    warnings.Add($"thuộc tính {label}: giá trị nhiều phần \"{whole}\" chưa dịch được, lấy theo val_id {src.ValId} → \"{byId}\"");
                }
                else
                {
                    unresolved.AddRange(parts.Where((_, i) => resolved[i] is null));
                    // Giữ phần giải được, bỏ phần còn lại kèm cảnh báo khi: cột danh sách ("Hong Kong, China" → "Trung Quốc"); có phần
                    // khớp THẲNG danh sách của mẫu ("voan, Ren" → "voan"); hoặc giá trị chọn từ danh sách Shopee (val_id khác 0) mà
                    // có phần giải được ("Batik, Others, Plain, thêu" → bỏ "thêu"). Chữ tự gõ (val_id 0) ở cột tùy chỉnh không thuộc
                    // các ca này: dấu phẩy có thể là một phần của giá trị nên giữ luật cũ bên dưới.
                    var partlyMatched = parts.Any(p => Direct(p) is not null) || (src.ValId != 0 && resolved.Any(r => r is not null));
                    if (isList || partlyMatched)
                    {
                        AddResolved();
                        warnings.Add($"thuộc tính {label}: bỏ phần chưa có trong từ điển/danh sách: {string.Join(", ", unresolved)}");
                    }
                    else if (src.ValId == 0 || mandatory)
                    {
                        // Tùy chỉnh: chữ người bán tự gõ (val_id 0), hoặc thuộc tính bắt buộc → ghi NGUYÊN cả chuỗi.
                        values.Add(whole);
                        warnings.Add(src.ValId == 0
                            ? $"thuộc tính {label}: giá trị tự gõ chưa dịch hết, ghi nguyên cả chuỗi \"{whole}\""
                            : $"thuộc tính bắt buộc {label}: chưa dịch hết, ghi nguyên cả chuỗi EN \"{whole}\"");
                    }
                    else
                        warnings.Add($"thuộc tính {label}: bỏ giá trị chưa có trong từ điển: \"{whole}\"");
                    // Chữ người bán tự gõ ở cột tùy chỉnh không cần từ điển; còn lại ghi để bổ sung.
                    if (isList || src.ValId != 0)
                        foreach (var u in unresolved) missing.Add(new MissingAttributeValue(attrId, src.Name, u));
                }
            }

            // ";" trong một giá trị đổi thành "," để Shopee không hiểu thành nhiều giá trị.
            values = values.Select(v => v.Replace(';', ',').Trim()).Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (values.Count > maxValues)
            {
                warnings.Add($"thuộc tính {label}: {values.Count} giá trị → {maxValues}");
                // "Others"/"Khác" là giá trị chung chung: khi phải cắt thì xếp xuống cuối ("Others, Shorts" → "Shorts", không phải "Khác").
                values = values.OrderBy(v => others.Contains(v) || AttributeKey(v) == "khác" ? 1 : 0).Take(maxValues).ToList();
            }
            if (values.Count == 0)
            {
                if (mandatory)
                    needsFix.Add($"thuộc tính bắt buộc {label}: giá trị \"{src.Value}\" chưa có trong từ điển/danh sách");
                continue;
            }
            cells[col.Code] = string.Join(";", values);
        }
        return cells;
    }

    /// <summary>Khoá so giá trị thuộc tính với danh sách của mẫu: làm sạch + NFC (<see cref="MassUploadText.Clean"/>), gộp khoảng
    /// trắng, trim, chữ thường.</summary>
    private static string AttributeKey(string value) => CollapseSpaces(MassUploadText.Clean(value)).Trim().ToLowerInvariant();

    /// <summary>Tách giá trị nhiều phần ngăn "," ("Casual, Elegant").</summary>
    private static List<string> SplitParts(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    // ── Chuỗi ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Cắt tên còn ≤ <paramref name="max"/> (đã làm sạch + NFC) rồi chống trùng (không phân biệt hoa thường). Lần xuất
    /// hiện ĐẦU của một tên giữ nguyên; các lần sau thêm hậu tố " 2", " 3"… chọn sao cho KHÔNG đụng bất kỳ tên đã cắt nào
    /// trong nhóm (["A","A","A 2"] → "A", "A 3", "A 2").
    /// </summary>
    private static List<string> UniqueCut(IEnumerable<string> names, int max, string emptyName, List<string> warnings,
        string label)
    {
        var originals = names.ToList();
        var cut = originals.Select(o =>
        {
            var c = HardCut(CollapseSpaces(MassUploadText.Clean(o)), max);
            return c.Length == 0 ? HardCut(emptyName, max) : c;
        }).ToList();
        var reserved = new HashSet<string>(cut, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        for (var i = 0; i < cut.Count; i++)
        {
            var c = cut[i];
            if (!used.Add(c))
            {
                for (var k = 2; ; k++)
                {
                    var suffix = " " + k.ToString(CultureInfo.InvariantCulture);
                    var candidate = HardCut(cut[i], max - suffix.Length) + suffix;
                    if (reserved.Contains(candidate) || used.Contains(candidate)) continue;
                    c = candidate;
                    break;
                }
                used.Add(c);
            }
            if (c != CollapseSpaces(MassUploadText.Clean(originals[i]))) warnings.Add($"{label}: \"{originals[i]}\" → \"{c}\"");
            result.Add(c);
        }
        return result;
    }

    /// <summary>Cắt còn ≤ <paramref name="max"/> ở ranh giới từ (khoảng trắng cuối cùng nếu không quá gần đầu).</summary>
    internal static string CutAtWord(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = HardCut(s, max);
        var sp = cut.LastIndexOf(' ');
        if (sp >= max * 6 / 10) cut = cut[..sp];
        return cut.TrimEnd();
    }

    /// <summary>Cắt cứng còn ≤ <paramref name="max"/> đơn vị UTF-16, không tách đôi cặp surrogate (emoji).</summary>
    internal static string HardCut(string s, int max)
    {
        if (max <= 0) return "";
        if (s.Length <= max) return s.Trim();
        var n = max;
        if (char.IsHighSurrogate(s[n - 1])) n--;
        return s[..n].Trim();
    }

    private static string CollapseSpaces(string s) =>
        string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
