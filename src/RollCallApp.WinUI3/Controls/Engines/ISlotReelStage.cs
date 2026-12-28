using Windows.UI.Text;

namespace RollCallApp.WinUI3.Controls.Engines;

internal interface ISlotReelStage
{
    bool IsInstallProgressMode { get; }
    double CellHeight { get; }
    double CurrentLogicalNaturalWidth { get; set; }
    double TargetFitScale { get; set; }
    bool IsFitScaleAnimating { get; }
    bool IsCelebrating { get; }
    IReadOnlyList<SlotUnit> Reels { get; }

    List<SlotUnit> GetActiveReels();
    void AddReel(SlotUnit reel);
    void InsertReelAfter(SlotUnit existing, SlotUnit reel);
    void ReplaceReelList(IReadOnlyList<SlotUnit> orderedReels);
    void RemoveReelAt(int index);
    void ClearAllReels();

    SlotUnit CreateColumn(
        SlotKind kind,
        string initialGlyph,
        double x,
        double width,
        int poolIndex,
        double cruiseSpeed,
        SlotPoolKind poolKind = SlotPoolKind.Cjk);

    string PickPoolChar(int poolIndex, SlotPoolKind kind, string avoid);
    string PickCharForColumn(SlotUnit reel, string avoid);
    SlotPoolKind ClassifyPoolKind(string grapheme);
    string[] SplitTextElements(string text);

    double ComputeFitScaleForNaturalWidth(double totalNaturalWidth);
    void SnapFitScale(double scale);
    void AnimateFitScaleTo(double targetScale, double duration);
    void StepFitScale(double dt);
    void ResetStageTransformScale();

    void StartCelebration();
    void ResetCelebration();
    double StepCelebration(double dt);

    void RenderAllReels(double bounceScale);
    void EnsureRenderingLoop();
    void StopRenderingLoop();

    void SetMode(bool installProgressMode);
    void ConfigureSurface(
        bool installProgressMode,
        double glyphFontSize,
        FontWeight glyphFontWeight,
        double cellHeight,
        bool enableEdgeFade,
        bool enableDropShadow,
        bool useSurfaceOverride,
        bool darkSurfaceOverride);
    void UpdateDesktopSurfaceTheme(bool darkDesktopSurface);

    void RaiseRevealCompleted();
    void RaiseDeveloperChoreographyCompleted();
    void RaiseDeveloperRollBackCompleted(bool returnedToEmptyState);
    void RaiseProgressChanged(double percentage);
    void RaiseInstallProgressCompleted();
}
