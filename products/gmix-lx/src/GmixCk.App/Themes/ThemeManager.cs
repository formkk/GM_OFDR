using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace GmixCk.App.Themes
{
    /// <summary>可切换的界面色调。</summary>
    public enum ThemeKind
    {
        Blue,
        TsinghuaPurple,
        Dopamine,
        IndustrialOrange,
        CrtGreen,
        Nord
    }

    /// <summary>
    /// 运行时色调切换：更新 Tokens.xaml 的颜色资源，画刷通过 DynamicResource
    /// 自动刷新，已加载的界面和 CurvePlotControl 缓存的画笔会一起更新。
    /// </summary>
    public static class ThemeManager
    {
        public static ThemeKind Current { get; private set; } = ThemeKind.TsinghuaPurple;

        /// <summary>画刷资源替换完成后触发，供 CurvePlotControl 重新读取缓存。</summary>
        public static event Action ThemeChanged;

        public static void Apply(ThemeKind kind)
        {
            if (Application.Current == null) return;

            ThemePalette palette = PaletteOf(kind);
            foreach (KeyValuePair<string, Color> item in palette.Colors)
            {
                if (!item.Key.EndsWith("Brush", StringComparison.Ordinal)) continue;
                Application.Current.Resources[item.Key] = new SolidColorBrush(item.Value);
            }

            CreateGradient("PanelBackgroundBrush", palette, "PanelTopColor", "PanelBottomColor");
            CreateGradient("ActionGradientBrush", palette, "ActionTopColor", "ActionBottomColor");
            CreateGradient("ActionPressedGradientBrush", palette, "ActionPressedTopColor", "ActionPressedBottomColor");

            Current = kind;
            Action handler = ThemeChanged;
            if (handler != null) handler();
        }

        static void CreateGradient(string brushKey, ThemePalette palette, string topKey, string bottomKey)
        {
            var brush = new LinearGradientBrush(
                palette.Colors[topKey], palette.Colors[bottomKey],
                new Point(0, 0), new Point(0, 1));
            Application.Current.Resources[brushKey] = brush;
        }

        static Color Hex(string value)
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }

        static ThemePalette PaletteOf(ThemeKind kind)
        {
            switch (kind)
            {
                case ThemeKind.Blue: return Blue;
                case ThemeKind.Dopamine: return Dopamine;
                case ThemeKind.IndustrialOrange: return IndustrialOrange;
                case ThemeKind.CrtGreen: return CrtGreen;
                case ThemeKind.Nord: return Nord;
                default: return TsinghuaPurple;
            }
        }

        sealed class ThemePalette
        {
            public readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>();
        }

        // 蓝色调：参考 One Dark Pro。中性冷灰底 + 蓝主色 + 琥珀高注意力 + 青绿曲线。
        static readonly ThemePalette Blue = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#1B1F24") },
                { "CardBackgroundBrush", Hex("#232830") },
                { "InputBackgroundBrush", Hex("#1F242A") },
                { "HeaderBackgroundBrush", Hex("#2A313A") },
                { "BorderBrush", Hex("#363E49") },
                { "AccentBrush", Hex("#4C8DFF") },
                { "AccentPressedBrush", Hex("#3B76DB") },
                { "ActionBrush", Hex("#4C8DFF") },
                { "ActionPressedBrush", Hex("#3B76DB") },
                { "TextPrimaryBrush", Hex("#E6EAF0") },
                { "TextMutedBrush", Hex("#98A2B0") },
                { "DangerBrush", Hex("#E06C75") },
                { "SuccessBrush", Hex("#4CC46A") },
                { "HighlightBrush", Hex("#60A5FA") },
                { "RowFailureBrush", Hex("#2C2426") },
                { "GroupBandOddBrush", Hex("#232830") },
                { "GroupBandEvenBrush", Hex("#262D36") },
                { "GroupTintBrush", Hex("#2C3846") },
                { "GridLineBrush", Hex("#2F3640") },
                { "AxisBrush", Hex("#737D8A") },
                { "CurveBrush", Hex("#98C379") },
                { "PeakBrush", Hex("#D19A66") },
                { "RoiBackgroundBrush", Hex("#1A4C8DFF") },
                { "CursorABrush", Hex("#E5C07B") },
                { "CursorBBrush", Hex("#56B6C2") },
                { "CursorBandBrush", Hex("#1E4C8DFF") },
                { "ThresholdBrush", Hex("#5D6672") },
                { "ReferenceBrush", Hex("#C8AE72") },
                { "ReferenceHighlightBrush", Hex("#E0C383") },
                { "PeakLabelBrush", Hex("#E6EAF0") },
                { "HoverBrush", Hex("#98A2B0") },
                { "HoverBackgroundBrush", Hex("#2C333C") },
                { "PassBackgroundBrush", Hex("#1E3526") },
                { "FailBackgroundBrush", Hex("#3A2427") },
                { "ContinuousIdleBrush", Hex("#3B76DB") },
                { "ContinuousRunningBrush", Hex("#8E3038") },
                { "PanelTopColor", Hex("#2A313A") },
                { "PanelBottomColor", Hex("#232830") },
                { "ActionTopColor", Hex("#5E9BFF") },
                { "ActionBottomColor", Hex("#3B76DB") },
                { "ActionPressedTopColor", Hex("#4C8DFF") },
                { "ActionPressedBottomColor", Hex("#2F63B8") }
            }
        };

        // 清华紫：参考 Tokyo Night。墨蓝底 + 紫主色 + 天青高注意力。
        static readonly ThemePalette TsinghuaPurple = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#12131C") },
                { "CardBackgroundBrush", Hex("#1B1D2B") },
                { "InputBackgroundBrush", Hex("#171926") },
                { "HeaderBackgroundBrush", Hex("#232638") },
                { "BorderBrush", Hex("#2F3450") },
                { "AccentBrush", Hex("#8B5CF6") },
                { "AccentPressedBrush", Hex("#7C3AED") },
                { "ActionBrush", Hex("#8B5CF6") },
                { "ActionPressedBrush", Hex("#7C3AED") },
                { "TextPrimaryBrush", Hex("#D8DDF2") },
                { "TextMutedBrush", Hex("#9AA3C2") },
                { "DangerBrush", Hex("#F7768E") },
                { "SuccessBrush", Hex("#9ECE6A") },
                { "HighlightBrush", Hex("#C4B5FD") },
                { "RowFailureBrush", Hex("#2A1F2C") },
                { "GroupBandOddBrush", Hex("#1B1D2B") },
                { "GroupBandEvenBrush", Hex("#202337") },
                { "GroupTintBrush", Hex("#2A2B4A") },
                { "GridLineBrush", Hex("#262A3D") },
                { "AxisBrush", Hex("#6E7590") },
                { "CurveBrush", Hex("#7AA2F7") },
                { "PeakBrush", Hex("#E0AF68") },
                { "RoiBackgroundBrush", Hex("#1A8B5CF6") },
                { "CursorABrush", Hex("#E0AF68") },
                { "CursorBBrush", Hex("#7DCFFF") },
                { "CursorBandBrush", Hex("#1E8B5CF6") },
                { "ThresholdBrush", Hex("#565D78") },
                { "ReferenceBrush", Hex("#8FA3D9") },
                { "ReferenceHighlightBrush", Hex("#B7C5EE") },
                { "PeakLabelBrush", Hex("#E4E8F7") },
                { "HoverBrush", Hex("#9AA3C2") },
                { "HoverBackgroundBrush", Hex("#232638") },
                { "PassBackgroundBrush", Hex("#1B2E2B") },
                { "FailBackgroundBrush", Hex("#38222C") },
                { "ContinuousIdleBrush", Hex("#3B2F63") },
                { "ContinuousRunningBrush", Hex("#8E3038") },
                { "PanelTopColor", Hex("#232638") },
                { "PanelBottomColor", Hex("#1B1D2B") },
                { "ActionTopColor", Hex("#A78BFA") },
                { "ActionBottomColor", Hex("#7C3AED") },
                { "ActionPressedTopColor", Hex("#8B5CF6") },
                { "ActionPressedBottomColor", Hex("#6D28D9") }
            }
        };

        // 多巴胺：参考 GitHub Light。白底 + 蓝主色 + 琥珀高注意力，保留明快感但收敛饱和度。
        static readonly ThemePalette Dopamine = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#F6F8FA") },
                { "CardBackgroundBrush", Hex("#FFFFFF") },
                { "InputBackgroundBrush", Hex("#F6F8FA") },
                { "HeaderBackgroundBrush", Hex("#EAEEF2") },
                { "BorderBrush", Hex("#D0D7DE") },
                { "AccentBrush", Hex("#2563EB") },
                { "AccentPressedBrush", Hex("#1D4ED8") },
                { "ActionBrush", Hex("#2563EB") },
                { "ActionPressedBrush", Hex("#1D4ED8") },
                { "TextPrimaryBrush", Hex("#1F2328") },
                { "TextMutedBrush", Hex("#59636E") },
                { "DangerBrush", Hex("#B91C1C") },
                { "SuccessBrush", Hex("#15803D") },
                { "HighlightBrush", Hex("#2E7D32") },
                { "RowFailureBrush", Hex("#FDECEC") },
                { "GroupBandOddBrush", Hex("#FFFFFF") },
                { "GroupBandEvenBrush", Hex("#F7F9FC") },
                { "GroupTintBrush", Hex("#E4EEFB") },
                { "GridLineBrush", Hex("#E4E8ED") },
                { "AxisBrush", Hex("#6B7480") },
                { "CurveBrush", Hex("#0E7490") },
                { "PeakBrush", Hex("#C2410C") },
                { "RoiBackgroundBrush", Hex("#1A2563EB") },
                { "CursorABrush", Hex("#B45309") },
                { "CursorBBrush", Hex("#0F766E") },
                { "CursorBandBrush", Hex("#1E2563EB") },
                { "ThresholdBrush", Hex("#A0A8B3") },
                { "ReferenceBrush", Hex("#8A6D2F") },
                { "ReferenceHighlightBrush", Hex("#6B5220") },
                { "PeakLabelBrush", Hex("#1F2328") },
                { "HoverBrush", Hex("#59636E") },
                { "HoverBackgroundBrush", Hex("#EEF2F7") },
                { "PassBackgroundBrush", Hex("#E7F6EC") },
                { "FailBackgroundBrush", Hex("#FDEBEB") },
                { "ContinuousIdleBrush", Hex("#2563EB") },
                { "ContinuousRunningBrush", Hex("#B91C1C") },
                { "PanelTopColor", Hex("#FFFFFF") },
                { "PanelBottomColor", Hex("#F4F7FA") },
                { "ActionTopColor", Hex("#3B82F6") },
                { "ActionBottomColor", Hex("#1D4ED8") },
                { "ActionPressedTopColor", Hex("#2563EB") },
                { "ActionPressedBottomColor", Hex("#1E40AF") }
            }
        };

        // 工业炭黑 + 安全橙（用户认可的基准方案，保持不变）。
        static readonly ThemePalette IndustrialOrange = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#1A1A1A") },
                { "CardBackgroundBrush", Hex("#252525") },
                { "InputBackgroundBrush", Hex("#1F1F1F") },
                { "HeaderBackgroundBrush", Hex("#2E2E2E") },
                { "BorderBrush", Hex("#3A3A3A") },
                { "AccentBrush", Hex("#FF7A00") },
                { "AccentPressedBrush", Hex("#E06A00") },
                { "ActionBrush", Hex("#FF7A00") },
                { "ActionPressedBrush", Hex("#E06A00") },
                { "TextPrimaryBrush", Hex("#F2F2F2") },
                { "TextMutedBrush", Hex("#A0A0A0") },
                { "DangerBrush", Hex("#E53935") },
                { "SuccessBrush", Hex("#43A047") },
                { "HighlightBrush", Hex("#FFB300") },
                { "RowFailureBrush", Hex("#2E2222") },
                { "GroupBandOddBrush", Hex("#252525") },
                { "GroupBandEvenBrush", Hex("#2A2A2A") },
                { "GroupTintBrush", Hex("#3A2E22") },
                { "GridLineBrush", Hex("#333333") },
                { "AxisBrush", Hex("#808080") },
                { "CurveBrush", Hex("#FFB300") },
                { "PeakBrush", Hex("#FFD600") },
                { "RoiBackgroundBrush", Hex("#33FF7A00") },
                { "CursorABrush", Hex("#FF7A00") },
                { "CursorBBrush", Hex("#4FC3F7") },
                { "CursorBandBrush", Hex("#2EFF7A00") },
                { "ThresholdBrush", Hex("#5A5A5A") },
                { "ReferenceBrush", Hex("#B0BEC5") },
                { "ReferenceHighlightBrush", Hex("#CFD8DC") },
                { "PeakLabelBrush", Hex("#F2F2F2") },
                { "HoverBrush", Hex("#B0B0B0") },
                { "HoverBackgroundBrush", Hex("#2E2E2E") },
                { "PassBackgroundBrush", Hex("#1E3A27") },
                { "FailBackgroundBrush", Hex("#3A2226") },
                { "ContinuousIdleBrush", Hex("#FF7A00") },
                { "ContinuousRunningBrush", Hex("#E53935") },
                { "PanelTopColor", Hex("#2E2E2E") },
                { "PanelBottomColor", Hex("#252525") },
                { "ActionTopColor", Hex("#FF8F1F") },
                { "ActionBottomColor", Hex("#E06A00") },
                { "ActionPressedTopColor", Hex("#E06A00") },
                { "ActionPressedBottomColor", Hex("#B85500") }
            }
        };

        // 早期 CRT 终端：碳黑底 + 荧光绿。主色用磷光绿，高亮为同族亮绿。
        static readonly ThemePalette CrtGreen = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#050A06") },
                { "CardBackgroundBrush", Hex("#0A120B") },
                { "InputBackgroundBrush", Hex("#070D08") },
                { "HeaderBackgroundBrush", Hex("#101C12") },
                { "BorderBrush", Hex("#1E3A22") },
                { "AccentBrush", Hex("#22C55E") },
                { "AccentPressedBrush", Hex("#16A34A") },
                { "ActionBrush", Hex("#22C55E") },
                { "ActionPressedBrush", Hex("#16A34A") },
                { "TextPrimaryBrush", Hex("#D8FFD8") },
                { "TextMutedBrush", Hex("#7BAE7F") },
                { "DangerBrush", Hex("#F87171") },
                { "SuccessBrush", Hex("#4ADE80") },
                { "HighlightBrush", Hex("#86EFAC") },
                { "RowFailureBrush", Hex("#241516") },
                { "GroupBandOddBrush", Hex("#0A120B") },
                { "GroupBandEvenBrush", Hex("#0D160E") },
                { "GroupTintBrush", Hex("#16301C") },
                { "GridLineBrush", Hex("#16241A") },
                { "AxisBrush", Hex("#4E7355") },
                { "CurveBrush", Hex("#39FF14") },
                { "PeakBrush", Hex("#CCFF66") },
                { "RoiBackgroundBrush", Hex("#1A22C55E") },
                { "CursorABrush", Hex("#FFB000") },
                { "CursorBBrush", Hex("#66FFDA") },
                { "CursorBandBrush", Hex("#1E22C55E") },
                { "ThresholdBrush", Hex("#2E4A32") },
                { "ReferenceBrush", Hex("#6AAF6F") },
                { "ReferenceHighlightBrush", Hex("#98D79C") },
                { "PeakLabelBrush", Hex("#D8FFD8") },
                { "HoverBrush", Hex("#7BAE7F") },
                { "HoverBackgroundBrush", Hex("#122415") },
                { "PassBackgroundBrush", Hex("#0E2A17") },
                { "FailBackgroundBrush", Hex("#2A1414") },
                { "ContinuousIdleBrush", Hex("#16A34A") },
                { "ContinuousRunningBrush", Hex("#B91C1C") },
                { "PanelTopColor", Hex("#101C12") },
                { "PanelBottomColor", Hex("#0A120B") },
                { "ActionTopColor", Hex("#4ADE80") },
                { "ActionBottomColor", Hex("#16A34A") },
                { "ActionPressedTopColor", Hex("#22C55E") },
                { "ActionPressedBottomColor", Hex("#15803D") }
            }
        };

        // Nord 极夜蓝灰：按官方色板取色，页面压暗一阶以拉出层次。
        static readonly ThemePalette Nord = new ThemePalette
        {
            Colors =
            {
                { "PageBackgroundBrush", Hex("#242933") },
                { "CardBackgroundBrush", Hex("#2E3440") },
                { "InputBackgroundBrush", Hex("#2A303B") },
                { "HeaderBackgroundBrush", Hex("#3B4252") },
                { "BorderBrush", Hex("#4C566A") },
                { "AccentBrush", Hex("#5E81AC") },
                { "AccentPressedBrush", Hex("#4C6A92") },
                { "ActionBrush", Hex("#5E81AC") },
                { "ActionPressedBrush", Hex("#4C6A92") },
                { "TextPrimaryBrush", Hex("#ECEFF4") },
                { "TextMutedBrush", Hex("#A9B4C4") },
                { "DangerBrush", Hex("#BF616A") },
                { "SuccessBrush", Hex("#A3BE8C") },
                { "HighlightBrush", Hex("#88C0D0") },
                { "RowFailureBrush", Hex("#3A2F35") },
                { "GroupBandOddBrush", Hex("#2E3440") },
                { "GroupBandEvenBrush", Hex("#333A47") },
                { "GroupTintBrush", Hex("#3B4A5E") },
                { "GridLineBrush", Hex("#3B4252") },
                { "AxisBrush", Hex("#7B8698") },
                { "CurveBrush", Hex("#88C0D0") },
                { "PeakBrush", Hex("#D08770") },
                { "RoiBackgroundBrush", Hex("#1A88C0D0") },
                { "CursorABrush", Hex("#EBCB8B") },
                { "CursorBBrush", Hex("#8FBCBB") },
                { "CursorBandBrush", Hex("#1E88C0D0") },
                { "ThresholdBrush", Hex("#5A6478") },
                { "ReferenceBrush", Hex("#B8A06A") },
                { "ReferenceHighlightBrush", Hex("#D9C48C") },
                { "PeakLabelBrush", Hex("#ECEFF4") },
                { "HoverBrush", Hex("#A9B4C4") },
                { "HoverBackgroundBrush", Hex("#3B4252") },
                { "PassBackgroundBrush", Hex("#2D3A31") },
                { "FailBackgroundBrush", Hex("#3D2E31") },
                { "ContinuousIdleBrush", Hex("#5E81AC") },
                { "ContinuousRunningBrush", Hex("#BF616A") },
                { "PanelTopColor", Hex("#3B4252") },
                { "PanelBottomColor", Hex("#2E3440") },
                { "ActionTopColor", Hex("#81A1C1") },
                { "ActionBottomColor", Hex("#5E81AC") },
                { "ActionPressedTopColor", Hex("#5E81AC") },
                { "ActionPressedBottomColor", Hex("#4C6A92") }
            }
        };
    }
}
