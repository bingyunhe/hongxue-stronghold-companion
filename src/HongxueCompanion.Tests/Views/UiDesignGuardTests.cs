using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace HongxueCompanion.Tests.Views;

public sealed class UiDesignGuardTests
{
    private static string AppRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath("../../HongxueCompanion.App", Path.GetDirectoryName(file)!);

    private static readonly string Themes = Path.Combine(AppRoot(), "Resources", "Themes");
    private static readonly XName Key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");

    private static Dictionary<string, XName> Palette(string file) =>
        XDocument.Load(Path.Combine(Themes, file)).Root!.Elements()
            .ToDictionary(element => element.Attribute(Key)!.Value, element => element.Name);

    [Fact]
    public void GeneratedThemesHaveIdenticalKeysAndTypes()
    {
        var expected = from theme in new[] { "Terminal", "Ursus", "Closure" }
                       from mode in new[] { "Light", "Dark" }
                       select $"{theme}.{mode}.xaml";
        Assert.Equal(expected.Order(), Directory.GetFiles(Themes, "*.xaml").Select(Path.GetFileName).Order());

        var reference = Palette("Terminal.Dark.xaml");
        Assert.NotEmpty(reference);
        foreach (var file in expected)
        {
            var actual = Palette(file);
            var missing = reference.Except(actual).Select(pair => pair.Key);
            var extra = actual.Except(reference).Select(pair => pair.Key);
            Assert.True(!missing.Any() && !extra.Any(),
                $"{file} 缺失或类型不符 [{string.Join(", ", missing)}]，多出或类型不符 [{string.Join(", ", extra)}]");
        }
    }

    private static IEnumerable<string> Sources(string pattern) =>
        Directory.EnumerateFiles(AppRoot(), pattern, SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(AppRoot(), path).Replace('\\', '/'))
            .Where(file => !file.StartsWith("obj/") && !file.StartsWith("bin/") &&
                file != "Resources/Logo.xaml" && Path.GetDirectoryName(file) != Path.Combine("Resources", "Themes"));

    private static readonly Regex StaticKey = new(
        """\{(?:\w+:)?StaticResource(?:Extension)?\s+(?:ResourceKey\s*=\s*)?['"]?([\w.]+)""");
    private static readonly Regex Hex = new(@"#(?:[a-fA-F0-9]{8}|[a-fA-F0-9]{6}|[a-fA-F0-9]{3,4})\b");
    private static readonly Regex Brush = new(
        @"\b(?:Brushes|Colors)\s*\.\s*\w+|\bColor\s*\.\s*From(?:Rgb|Argb)\s*\(\s*(?:0[xX][\da-fA-F]+|\d+)(?:\s*,\s*(?:0[xX][\da-fA-F]+|\d+)){2,3}\s*\)");

    [Fact]
    public void XamlUsesDynamicThemeResources()
    {
        var keys = Palette("Terminal.Dark.xaml").Keys.ToHashSet();
        // ThemeManager.Apply also reassigns these aliases on every switch.
        keys.UnionWith(["PanelTabActiveBrush", "PlannerTabActiveBrush", "PlannerNavigationBrush"]);
        var errors = new List<string>();
        foreach (var file in Sources("*.xaml"))
        {
            var document = XDocument.Load(Path.Combine(AppRoot(), file), LoadOptions.SetLineInfo);
            foreach (var attribute in document.Descendants().Attributes())
            {
                if (attribute.Parent!.Name.LocalName is "StaticResource" or "StaticResourceExtension"
                    && attribute.Name.LocalName == "ResourceKey")
                    Check(attribute.Value.Trim());
                foreach (Match match in StaticKey.Matches(attribute.Value))
                    Check(match.Groups[1].Value);

                void Check(string key)
                {
                    if (keys.Contains(key))
                        errors.Add($"{file}:{((IXmlLineInfo)attribute).LineNumber} 请改用 DynamicResource {key}");
                }
            }
        }
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    public void FixedColorsCannotGrowOrLeaveStaleEntries()
    {
        var remaining = ExistingColors();
        var errors = new List<string>();
        foreach (var file in Sources("*.xaml").Concat(Sources("*.cs")))
        {
            var source = File.ReadAllText(Path.Combine(AppRoot(), file));
            // Preserve line numbers. Skip comments without treating // inside C# strings as a comment.
            var xaml = file.EndsWith(".xaml");
            var pattern = xaml ? @"<!--[\s\S]*?-->" : """ "(?:\\.|[^"\\])*" | //[^\n]* | /\*[\s\S]*?\*/ """;
            source = Regex.Replace(source, pattern, m => m.Value.StartsWith('"') ? m.Value :
                new string('\n', m.Value.Count(c => c == '\n')), RegexOptions.IgnorePatternWhitespace);
            foreach (var regex in new[] { Hex, Brush })
                foreach (Match match in regex.Matches(source))
                    Count(Regex.Replace(match.Value, @"\s+", ""), source.AsSpan(0, match.Index).Count('\n') + 1);

            if (!xaml) continue;
            foreach (var attr in XDocument.Parse(source, LoadOptions.SetLineInfo).Descendants().Attributes())
            {
                var property = attr.Name.LocalName == "Value" ? (string?)attr.Parent!.Attribute("Property") : attr.Name.LocalName;
                if (property?.Split('.')[^1] is not ("Background" or "Foreground" or "Fill" or "Stroke" or "Color" or "Brush" or "BorderBrush"))
                    continue;
                var value = attr.Value.Trim();
                if (value != "Transparent" && typeof(System.Windows.Media.Colors).GetProperty(value) != null)
                    Count(value, ((IXmlLineInfo)attr).LineNumber);
            }

            void Count(string color, int line)
            {
                var key = (file, color);
                if (remaining.GetValueOrDefault(key) == 0)
                    errors.Add($"{file}:{line} 新增固定色 {color}，请复用主题资源");
                else
                    remaining[key]--;
            }
        }
        foreach (var (key, count) in remaining)
            if (count > 0)
                errors.Add($"{key.File} 的 {key.Color} 已减少 {count} 处，请缩减或删除白名单条目");
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    // 只减不增。按文件和颜色逐次扣减，同文件重复使用旧色也会失败。
    private static Dictionary<(string File, string Color), int> ExistingColors()
    {
        var colors = new Dictionary<(string, string), int>();
        void Add(string file, params (string Color, int Count)[] entries)
        {
            foreach (var (color, count) in entries)
                colors.Add((file, color), count);
        }

        // 装备命中区
        Add("Controls/EquipmentVisual.cs",
            ("Brushes.Transparent", 1));
        // 悬浮卡命中区
        Add("Controls/HoverDetails.cs",
            ("Brushes.Transparent", 1));
        // 固定卡命中区
        Add("Controls/PinnedDetails.cs",
            ("Brushes.Transparent", 1));
        // 默认头像渐变与对比字
        Add("Controls/SklandDoctorAvatar.cs",
            ("Brushes.White", 1), ("Color.FromRgb(105,66,198)", 1), ("Color.FromRgb(32,108,174)", 1));
        // 主按钮白字、战略全息装饰与深底
        Add("Resources/Styles.xaml",
            ("White", 1), ("#6EE7B7", 1), ("#5EEAD4", 1), ("#93C5FD", 1), ("#D8B4FE", 1), ("#A7F3D0", 1),
            ("#BAE6FD", 1), ("#E9D5FF", 1), ("#F2FFFFFF", 1), ("#7399F6E4", 1), ("#00C4B5FD", 1),
            ("#FFFFFF", 1), ("#DF0E121A", 1));
        // 地图角色与地形、透明命中区、着色回退
        Add("Views/DeployView.xaml.cs",
            ("Color.FromRgb(0x4C,0x8D,0xFF)", 1), ("Color.FromRgb(0xB0,0x7C,0xFF)", 1),
            ("Color.FromArgb(0x38,0x4C,0x8D,0xFF)", 1), ("Color.FromRgb(0x39,0xD0,0xFF)", 1),
            ("Color.FromRgb(0x00,0x7E,0xAC)", 1), ("Color.FromRgb(0xE8,0xC0,0x60)", 1),
            ("Brushes.Transparent", 6), ("Colors.Gray", 1));
        // 移除图标
        Add("Views/LineupListView.xaml",
            ("White", 1));
        // 角标对比字
        // 图鉴图块深底
        Add("Views/ReferenceCatalogueView.xaml",
            ("#25363A", 1));
        // 商店自选色上的对比描边与图文
        Add("Views/ShopMarkerBadge.cs",
            ("Brushes.White", 3));
        // 商店标记预设色及未选边框
        Add("Views/ShopMarkerRow.xaml.cs",
            ("#4CAF50", 1), ("#FF9800", 1), ("#D32F2F", 1), ("#C2185B", 1), ("#7B41CC", 1), ("#2365C4", 1),
            ("#007F87", 1), ("#374151", 1), ("Brushes.Transparent", 1));
        // 商店规则默认值
        Add("Views/ShopMarkerSettingsCard.xaml.cs",
            ("#2365C4", 1));
        // 战绩角标及透明度蒙版
        Add("Views/SklandHistoryView.xaml",
            ("#DD0E121A", 1), ("#F59E0B", 1), ("Black", 1));
        // 主按钮对比字
        Add("Windows/LineupEditorWindow.xaml",
            ("White", 1));
        // 编辑器命中区和空槽
        Add("Windows/LineupEditorWindow.xaml.cs",
            ("Brushes.Transparent", 5));
        // 游戏画面叠层的角色色、遮罩、对比字与阴影
        Add("Windows/OverlayWindow.xaml.cs",
            ("Color.FromArgb(0xD0,0x2E,0xCC,0x71)", 1), ("Color.FromArgb(0xD0,0x2E,0xD1,0xB4)", 1),
            ("Color.FromArgb(0xE0,0x4C,0x8D,0xFF)", 1), ("Color.FromArgb(0xD9,0x0A,0x0C,0x10)", 1),
            ("Color.FromRgb(0xFF,0x5A,0x5A)", 1), ("Color.FromRgb(0x4C,0x8D,0xFF)", 1),
            ("Color.FromRgb(0x2E,0xCC,0x71)", 1), ("Color.FromRgb(0xC7,0x7D,0xFF)", 1), ("Brushes.Black", 1),
            ("Brushes.White", 6), ("Colors.Black", 7), ("Color.FromArgb(0xCC,0x4C,0xAF,0x50)", 2),
            ("Color.FromArgb(0xCC,0xFF,0x98,0x00)", 2), ("Color.FromArgb(0x99,0x00,0x00,0x00)", 1),
            ("Color.FromRgb(0xCC,0xCC,0xCC)", 1), ("Color.FromArgb(1,0,0,0)", 1),
            ("Color.FromArgb(0xE6,0x00,0x00,0x00)", 1), ("Color.FromRgb(0xD3,0x2F,0x2F)", 1));
        // 采集灯、操作文字、跨主题预览色样与遮罩
        Add("Windows/SidePanelWindow.xaml",
            ("#50E6A0", 1), ("#FFCA50", 1), ("#FF6B78", 1), ("#60100D1D", 1), ("#FF0D1114", 1),
            ("#FF24383A", 2), ("#FF080B0D", 1), ("#FF3CCFC0", 2), ("#FF131A1D", 1), ("#FFD8CFBE", 1),
            ("#FFB5A88F", 2), ("#FF1C1B19", 1), ("#FFC8372A", 1), ("#FFF2EDE3", 1), ("#FF24211D", 1),
            ("#FFF5F3FA", 1), ("#FFD8D1EA", 2), ("#FF251E3E", 1), ("#FFE58AB8", 1), ("#FFFFFFFF", 1),
            ("#FF6A52D9", 1), ("#CC000000", 1));
        // 报告与分享图的固定渐变、徽标和对比字
        Add("Windows/SklandReportWindow.xaml",
            ("#2B2044", 1), ("#3D2C6B", 1), ("#2A345C", 1), ("#211936", 1), ("#34255C", 1), ("#1E2847", 1),
            ("#EAFAF7", 1), ("#EEF6FF", 1), ("#F5EEFF", 1), ("#2E5EEAD4", 1), ("#297DD3FC", 1),
            ("#33C4B5FD", 1), ("#24FFFFFF", 1), ("#38FFFFFF", 1), ("#17FFFFFF", 1), ("#1FFFFFFF", 1),
            ("#F8F6FC", 3), ("#86EFAC", 1), ("#FBBF24", 3), ("#302100", 2), ("#158049", 1), ("White", 3),
            ("#E3DFF4", 5));
        return colors;
    }
}
