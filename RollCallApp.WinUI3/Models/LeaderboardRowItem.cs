using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RollCallCore;
using Windows.UI;

namespace RollCallApp.WinUI3.Models;

public sealed class LeaderboardRowItem
{
    private const double MaxBarWidthDip = 104.0;

    private static readonly Color GoldBadgeColor = Color.FromArgb(255, 204, 142, 18);
    private static readonly Color SilverBadgeColor = Color.FromArgb(255, 122, 134, 154);
    private static readonly Color BronzeBadgeColor = Color.FromArgb(255, 178, 108, 62);
    private static readonly Color NeutralBadgeColor = Color.FromArgb(0, 0, 0, 0);

    public int Rank { get; }
    public string RankText { get; }
    public string Name { get; }
    public int DrawCount { get; }
    public string CountText { get; }
    public bool IsExcluded { get; }
    public double BarWidth { get; }
    public Visibility BarVisibility { get; }
    public Visibility MedalVisibility { get; }
    public Visibility PlainRankVisibility { get; }
    public Brush MedalBackground { get; }
    public Visibility ExcludedVisibility { get; }
    public double RowTextOpacity { get; }

    public LeaderboardRowItem(LeaderboardItem item, int maxDrawCount)
    {
        Rank = item.Rank;
        RankText = item.Rank.ToString();
        Name = item.Name;
        DrawCount = item.DrawCount;
        CountText = $"{item.DrawCount} 次";
        IsExcluded = item.IsExcluded;

        bool hasMedal = item.DrawCount > 0 && item.Rank is >= 1 and <= 3;
        MedalVisibility = hasMedal ? Visibility.Visible : Visibility.Collapsed;
        PlainRankVisibility = hasMedal ? Visibility.Collapsed : Visibility.Visible;
        Color badgeColor = hasMedal
            ? item.Rank switch
            {
                1 => GoldBadgeColor,
                2 => SilverBadgeColor,
                _ => BronzeBadgeColor
            }
            : NeutralBadgeColor;
        MedalBackground = new SolidColorBrush(badgeColor);

        if (item.DrawCount > 0 && maxDrawCount > 0)
        {
            double ratio = Math.Clamp((double)item.DrawCount / maxDrawCount, 0.0, 1.0);
            BarWidth = Math.Max(6.0, Math.Round(MaxBarWidthDip * ratio, 1));
            BarVisibility = Visibility.Visible;
        }
        else
        {
            BarWidth = 0.0;
            BarVisibility = Visibility.Collapsed;
        }

        ExcludedVisibility = item.IsExcluded ? Visibility.Visible : Visibility.Collapsed;
        RowTextOpacity = item.IsExcluded ? 0.52 : (item.DrawCount == 0 ? 0.72 : 1.0);
    }
}
