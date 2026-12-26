namespace Melotag.UI.Dialogs;

using Avalonia.Controls;
using Avalonia.Interactivity;
using Melotag.Core.Merge;
using Melotag.Core.Models;
using Melotag.Core.Sources;
using Melotag.Storage;
using Melotag.UI.Localization;
using Melotag.UI.Platform;
using Melotag.UI.ViewModels;

/// <summary>批量自动匹配前的选项：勾选字段、在线源、覆盖方式与置信度策略。</summary>
public partial class AutoMatchDialog : ModalView
{
    private const string FingerprintSourceId = "acoustid";

    public AutoMatchDialog()
    {
        InitializeComponent();
        HookNarrowMode();
    }

    public AutoMatchDialog(AppSettings settings, IReadOnlyList<ITagSource> sources, int fileCount)
    {
        InitializeComponent();
        HookNarrowMode();

        FileCountText.Text = Localizer.F("AutoMatch.FileCount", fileCount);
        TagSources.Load(sources, settings.Sources.Tags, SourceDefaults.Tags);

        RuleCombo.ItemsSource = new[]
        {
            Localizer.T("Merge.FillEmptyOnly"),
            Localizer.T("Merge.Replace"),
            Localizer.T("Merge.KeepExisting"),
        };
        RuleCombo.SelectedIndex = 1;

        ThresholdBox.Value = (decimal)Math.Clamp(settings.Search.AutoApplyThreshold, 0.5, 1);

        // 平台没有可用解码组件时开关禁用，并把可操作的诊断文案显示出来。
        var fingerprinter = PlatformServices.Fingerprinter;
        var available = fingerprinter is { IsAvailable: true };
        FingerprintBox.IsEnabled = available;
        FingerprintHint.IsVisible = !available;
        FingerprintHint.Text = fingerprinter?.AvailabilityError ?? Localizer.T("AutoMatch.FingerprintUnavailable");
    }

    public AutoMatchOptions? Options { get; private set; }

    private OverwriteRule Rule => RuleCombo.SelectedIndex switch
    {
        1 => OverwriteRule.Replace,
        2 => OverwriteRule.KeepExisting,
        _ => OverwriteRule.FillEmptyOnly,
    };

    private HashSet<FieldKey> SelectedFields()
    {
        var fields = new HashSet<FieldKey>();
        if (TitleCheck.IsChecked == true) fields.Add(FieldKey.Title);
        if (ArtistCheck.IsChecked == true) fields.Add(FieldKey.Artist);
        if (AlbumCheck.IsChecked == true) fields.Add(FieldKey.Album);
        if (AlbumArtistCheck.IsChecked == true) fields.Add(FieldKey.AlbumArtist);
        if (YearCheck.IsChecked == true) fields.Add(FieldKey.Year);
        if (TrackCheck.IsChecked == true) fields.Add(FieldKey.Track);
        if (DiscCheck.IsChecked == true) fields.Add(FieldKey.Disc);
        if (GenreCheck.IsChecked == true) fields.Add(FieldKey.Genre);
        if (CommentCheck.IsChecked == true) fields.Add(FieldKey.Comment);
        if (ComposerCheck.IsChecked == true) fields.Add(FieldKey.Composer);
        if (LyricsCheck.IsChecked == true) fields.Add(FieldKey.Lyrics);
        return fields;
    }

    private void OnStart(object? sender, RoutedEventArgs e)
    {
        var fields = SelectedFields();
        var includeCover = CoverCheck.IsChecked == true;

        if (fields.Count == 0 && !includeCover)
        {
            Message.Text = Localizer.T("AutoMatch.NeedField");
            return;
        }

        var sourceOrder = TagSources.GetOrderedIds();
        if (sourceOrder.Count == 0)
        {
            Message.Text = Localizer.T("AutoMatch.NeedSource");
            return;
        }

        var fingerprintFirst = FingerprintBox.IsChecked == true;
        if (fingerprintFirst)
        {
            // 指纹优先要求 AcoustID 在已勾选的在线来源里，不能绕过用户取消勾选的设置。
            if (!sourceOrder.Contains(FingerprintSourceId, StringComparer.OrdinalIgnoreCase))
            {
                Message.Text = Localizer.T("AutoMatch.NeedAcoustId");
                return;
            }

            // 指纹优先时 AcoustID 排第一；其余源保持用户顺序（查询不带文本，它们会直接返回空）。
            sourceOrder = new[] { FingerprintSourceId }
                .Concat(sourceOrder.Where(id => !string.Equals(id, FingerprintSourceId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        Options = new AutoMatchOptions(
            Rule,
            fields,
            includeCover,
            sourceOrder,
            Threshold: (double)(ThresholdBox.Value ?? 0.85m),
            AutoApply: AutoApplyBox.IsChecked == true,
            FingerprintFirst: fingerprintFirst);
        Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
