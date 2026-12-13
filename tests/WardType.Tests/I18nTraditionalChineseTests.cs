using System.Text.Json;
using WardType.Core.Localization;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// The built-in zh-TW pack is derived from the zh-CN strings, so a regression in the conversion table
/// silently ships Simplified characters to Traditional readers (once 227 of 865 strings). These tests
/// pin the derived pack to the exported JSON a user actually loads.
/// </summary>
[Collection("GlobalI18n")]
public sealed class I18nTraditionalChineseTests : IDisposable
{
    /// <summary>
    /// Han characters that only exist in Simplified Chinese but appear in the Simplified catalog, so they must
    /// never survive the conversion. 台 and 干 are intentionally absent: 平台/后台/干预 read correctly as-is.
    /// </summary>
    private const string SimplifiedOnlyCharacters =
        "与专业丢两个为义书于云仅从仓众优会体余侧关内写冲准凭击则刚创删别务动单占厂压参发" +
        "变号后吗启员响唤国坏块声处备复头夹学实对导将属带并库应开异弹强当录彻忆态悬户托执" +
        "扩扰护报拟拦择挂损换据携数断无旧时显暂机权条来极构标栏样检欧毁没浅测浏点热状独环" +
        "现盖盘码础确离积称稳签简类级纳线组细终绑结络绝统继绪续维绿缀缓编缩网联脱节荐获蓝" +
        "补装见规览触认议记许设访证识诊词译试话询该详语误请读调财败账贴车转软轻载较辅辑输" +
        "达过运还这进远连适选遥邮里钟钥钮链销锁错键镜长闭问闲间随隐静页顶项须预题颜饰馈驱" +
        "验齐边况筛壳";

    private readonly string _localesDirectory =
        Path.Combine(Path.GetTempPath(), "wardtype-zh-tw-" + Guid.NewGuid().ToString("N"));

    private LocalePack ExportedPack(string code)
    {
        Directory.CreateDirectory(_localesDirectory);
        I18n.ExportDefaultLanguagePacks(_localesDirectory);
        string path = Path.Combine(_localesDirectory, $"{code}.json");
        Assert.True(File.Exists(path), $"Built-in pack {code} was not exported to {path}.");
        return JsonSerializer.Deserialize<LocalePack>(File.ReadAllText(path))!;
    }

    [Fact]
    public void Traditional_Pack_Never_Contains_Simplified_Only_Characters()
    {
        var pack = ExportedPack(I18n.ZhTwCode);
        Assert.NotEmpty(pack.Translations);

        var offenders = new List<string>();
        foreach (var (key, value) in pack.Translations)
        {
            char bad = value.FirstOrDefault(SimplifiedOnlyCharacters.Contains);
            if (bad != default) offenders.Add($"{key}: '{bad}' in \"{value}\"");
        }

        Assert.True(offenders.Count == 0,
            $"Traditional pack still contains Simplified characters ({offenders.Count} strings):" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders.Take(20)));
    }

    [Fact]
    public void Traditional_Pack_Keeps_Taiwan_Terminology()
    {
        var pack = ExportedPack(I18n.ZhTwCode);

        Assert.Equal("全部恢復預設", pack.Translations["shortcuts.reset_all_defaults"]);
        Assert.Equal("沒有符合搜尋關鍵詞的項目。", pack.Translations["vault.no_logins_match_your_search"]);
        Assert.Equal("無法啟動 Bitwarden CLI 處理程序。", pack.Translations["cli.could_not_start_process"]);
    }

    /// <summary>
    /// Phrases are applied with longest-match-first scanning, so a term that happens to be a fragment of
    /// another word is no longer rewritten inside it (默认 used to turn 静默认证 into 靜預設證).
    /// </summary>
    [Fact]
    public void Phrase_Conversion_Does_Not_Corrupt_Words_Containing_A_Term()
    {
        var pack = ExportedPack(I18n.ZhTwCode);

        Assert.Equal(
            "在後台通過本地官方 CLI 靜默認證並直接解鎖保管庫，全程無需開啟命令列視窗。",
            pack.Translations["accounts.login.uses_local_cli"]);
        Assert.Equal("每次開啟快捷填寫面板時使用。面板內切換的模式僅在本次開啟時有效。",
            pack.Translations["settings.auto_type.default_fill_mode_description"]);
    }

    /// <summary>
    /// A correct character conversion still reads as Mainland Chinese for a few common terms, so the pack
    /// must use Taiwan wording: 欄位 not 字段, 軟體 not 軟件, 日誌 not 日志, 製作 not 制作, 支援 not 支持.
    /// </summary>
    [Fact]
    public void Traditional_Pack_Uses_Taiwan_Terminology_For_Fields_Software_And_Logs()
    {
        var pack = ExportedPack(I18n.ZhTwCode);
        string[] mainlandTerms = { "字段", "软件", "日志", "制作", "筛", "支持" };

        var offenders = new List<string>();
        foreach (var (key, value) in pack.Translations)
        {
            string? term = mainlandTerms.FirstOrDefault(value.Contains);
            if (term is not null) offenders.Add($"{key}: '{term}' in \"{value}\"");
        }

        Assert.True(offenders.Count == 0,
            $"Traditional pack still uses Mainland wording ({offenders.Count} strings):" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders.Take(20)));

        Assert.Equal("比對欄位", pack.Translations["rules.target_field"]);
        Assert.Equal("帳號篩選", pack.Translations["vault.account_filter"]);
        Assert.Equal("重新整理日誌", pack.Translations["updates.refresh_notes"]);
    }

    /// <summary>
    /// Characters whose Traditional form depends on the word, plus Mainland terms that Taiwan writes differently.
    /// 签 is 簽 in 簽名/簽章 but 籤 in 標籤, 制 stays in 控制/限制/機制 but becomes 製作/錄製, and
    /// 进程/数据/信息/添加/创建/菜单/内存/链接 all have a different Taiwan wording.
    /// </summary>
    [Fact]
    public void Traditional_Pack_Uses_Taiwan_Wording()
    {
        var pack = ExportedPack(I18n.ZhTwCode);

        string[] mainlandOnly = ["籤名", "錄制", "進程", "數據", "創建", "添加", "信息", "菜單", "內存", "鏈接", "并發"];
        var offenders = pack.Translations
            .SelectMany(pair => mainlandOnly
                .Where(term => pair.Value.Contains(term, StringComparison.Ordinal))
                .Select(term => $"{pair.Key}: '{term}' in \"{pair.Value}\""))
            .ToList();
        Assert.True(offenders.Count == 0,
            $"Traditional pack still uses Mainland wording ({offenders.Count} strings):" +
            Environment.NewLine + string.Join(Environment.NewLine, offenders.Take(20)));

        Assert.Equal("已取消錄製快捷鍵。", pack.Translations["shortcuts.shortcut_recording_canceled"]);
        Assert.Contains("發布者簽名核驗",
            pack.Translations["cli.download_complete_verifying_sha_256_publisher_signature"]);
        Assert.Equal("無法啟動 Bitwarden CLI 處理程序。", pack.Translations["cli.could_not_start_process"]);
        Assert.Equal("正在載入資料…", pack.Translations["settings.loading_vault"]);
    }

    public void Dispose()
    {
        try { Directory.Delete(_localesDirectory, recursive: true); } catch (IOException) { }
    }
}
