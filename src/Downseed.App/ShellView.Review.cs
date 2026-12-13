using Downseed.Core;
using Downseed.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Downseed.App;

/// <summary>
/// The review pass: the real window, the real row template, one frame per thing Hema has to look at, one short
/// caption under each. Every frame is the app's own Downloads page with rows seeded the way the shots mode seeds
/// them. Three frames carry something the build does not have yet (the button in variant a, and the extraction
/// sentences); those are drawn into the row's own free columns and the caption says so. Nothing else is faked.
/// </summary>
public sealed partial class ShellView
{
    private const string ReviewTag = "review";

    private TextBlock? _reviewCaption;
    private TextBlock? _reviewNote;

    private async Task SeedReviewAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        SizeWindow();
        ShowPage("downloads");

        var frames = new List<(string Caption, string Note, Action Draw)>
        {
            ("(أ) — اللي موجود دلوقتي: الجملة لوحدها، مفيش زر ولا أيقونة.", "", () =>
            {
                SeedNeedsPerson("a");
                Decorate("a", hideAction: true);
            }),
            ("(ب) — اللي لسه محتاج موافقة: نفس الجملة، وجنبها زر «افتح اللينك».", "", () =>
            {
                SeedNeedsPerson("b");
                Decorate("b", openLink: true);
            }),
            ("مقترح — قبل أول بايت: الرقم اللي بيتحرك هو الثواني، وجنبه السيرفر اللي بنجرّبه.", _text["review.serverOf"], () => SeedExtraction()),
            ("مقترح — بعد ٢٠ ثانية على نفس السيرفر: كلمة «بطيء» هي اللي بتظهر، مش الرقم.", _text["review.slow"], () => SeedExtraction()),
            ("مقترح — السيرفر رفض: العدّ بيتنازل، ورقم المحاولة مش رقم السيرفر.", _text["review.retry"], () => SeedRetry()),
            ("أول ما البايتات تبدأ: النسبة والسرعة والباقي، والبار هو اللي بيتحرك.", "", () => SeedDownloading()),
            ("متوقف بأمرك: كلمة واحدة في مكان الأرقام، والزر «أكمل».", "", () => SeedPaused()),
            ("أول مرة: الخانة اللي بتقول إيه اللي ينفع يتلزق.", "", () => RefreshEmptyState()),
            ("(404) ده رقم من السيرفر، اللي بيقرا مش محتاجه.", "", () => SeedReason("c1", "file_gone_404")),
            ("«الخادم» هنا، و«السيرفر» في باقي الشاشة — والجملة فصحى وسط كلام مصري.", "", () => SeedReason("c2", "wrong_file")),
            ("«لم يكن ممكنًا» محدش بيتكلم كده، والجملة مش بتقول يعمل إيه.", "", () => SeedReason("c3", "bad_copy_lost")),
            ("«اختفى من الرابط» مش واضح — المقصود إن السيرفر بقى مش بيقدّمه.", "", () => SeedReason("c4", "range_gone")),
            ("الصف ده بيقول له يفتح لينك، ومفيش حاجة قصاده يفتحها. عشان كده أنا مع (ب).", "", () =>
            {
                SeedNeedsPerson("a");
                Decorate("a", hideAction: true);
            }),
            ("سؤال واحد: الصف ده يبقى فيه زر «افتح اللينك»، ولا الجملة لوحدها؟", "", SeedQuestion),
        };

        var report = new List<string>
        {
            "review frames · " + DateTimeOffset.Now.ToString("u", System.Globalization.CultureInfo.InvariantCulture),
            "window 1366x768 · caption band = the bottom 92 rows",
            "",
        };
        var failures = 0;
        var warns = 0;
        byte[]? firstPixels = null;
        byte[]? secondPixels = null;
        var width = 0;
        var height = 0;

        var index = 1;
        foreach (var frame in frames)
        {
            ClearDecorations();
            _rows.Clear();
            Root.UpdateLayout();
            frame.Draw();
            RefreshEmptyState();
            Caption(frame.Caption, frame.Note);
            Root.UpdateLayout();
            await Task.Delay(150);
            Root.UpdateLayout();

            var name = "shot-" + index.ToString("00") + ".png";
            var path = Path.Combine(dir, name);
            var colours = 0;
            var shot = index;
            await CaptureAsync(path, 400, (pixels, w, h) =>
            {
                width = w;
                height = h;
                colours = ColourCount(pixels);
                if (shot == 1) firstPixels = pixels.ToArray();
                if (shot == 2) secondPixels = pixels.ToArray();
            });

            var bytes = new FileInfo(path).Length;
            // The measures that discriminate between frames: size, colour count, and (below) the a-versus-b pixel
            // difference. The caption-band ink and stroke counts were dropped: they read the separator line and the
            // band fill, so they returned the same number for fourteen different captions - a check that cannot fail.
            var verdict = "ok";
            if (bytes < 20_000) verdict = "FAIL blank-or-truncated: png under 20 KB";
            else if (colours < 200) verdict = "FAIL blank: under 200 distinct colours";
            if (verdict.StartsWith("FAIL", StringComparison.Ordinal)) failures++;
            if (verdict.StartsWith("WARN", StringComparison.Ordinal)) warns++;

            report.Add(name + "  " + bytes + " bytes  colours " + colours + "  " + verdict);
            Diag.Log("review: " + name + " " + verdict);
            index++;
        }

        // The one thing no single frame can prove: that the button in variant b actually drew. If it did not, the
        // two frames differ only in their captions - which sit in the band this comparison leaves out.
        if (firstPixels is not null && secondPixels is not null && width > 0)
        {
            var changed = 0;
            for (var y = 0; y < height - 92; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var at = (y * width + x) * 4;
                    if (firstPixels[at] != secondPixels[at] || firstPixels[at + 1] != secondPixels[at + 1] || firstPixels[at + 2] != secondPixels[at + 2]) changed++;
                }
            }
            var ok = changed >= 200;
            if (!ok) failures++;
            report.Add("");
            report.Add("variant a vs b above the caption band: " + changed + " pixels differ  " + (ok ? "ok" : "FAIL the button did not draw"));
            Diag.Log("review: a-vs-b " + changed + " pixels");
        }
        else
        {
            failures++;
            report.Add("variant a vs b: FAIL one of the two frames has no pixels");
        }

        report.Add("");
        report.Add(failures == 0 ? "PASS " + frames.Count + " frames" + (warns > 0 ? ", " + warns + " warning(s)" : "") : "FAIL " + failures);
        await File.WriteAllLinesAsync(Path.Combine(dir, "review-report.txt"), report);
        Diag.Log("review: " + report[^1]);
        Environment.ExitCode = failures == 0 ? 0 : 3;
        Application.Current.Exit();
    }


    private static int ColourCount(byte[] pixels)
    {
        var seen = new HashSet<int>();
        for (var at = 0; at + 3 < pixels.Length; at += 4)
        {
            seen.Add(pixels[at] << 16 | pixels[at + 1] << 8 | pixels[at + 2]);
        }
        return seen.Count;
    }

    /// <summary>One line under the window, in the app's own type, so the video needs no separate caption track.</summary>
    private void Caption(string text, string? note = null)
    {
        if (_reviewCaption is null)
        {
            var box = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x0B, 0x0D, 0x11)),
                BorderBrush = (Brush)Application.Current.Resources["Line"],
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(16, 10, 16, 12),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Tag = ReviewTag,
            };
            _reviewCaption = new TextBlock
            {
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["TextPrimary"],
            };
            _reviewNote = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
            };
            var stack = new StackPanel();
            stack.Children.Add(_reviewCaption);
            stack.Children.Add(_reviewNote);
            box.Child = stack;
            Grid.SetRow(box, 1);
            if (Root is Grid root) root.Children.Add(box);
        }
        _reviewCaption.Text = text;
        // The annotation lives here, in the caption band, and never over a row: an explanation drawn on top of the
        // thing it explains turns both into a pile of glyphs, which is worse than no explanation.
        if (_reviewNote is not null)
        {
            _reviewNote.Text = note ?? "";
            _reviewNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>Removes everything this pass added to a row container, so a decoration cannot ride a recycled
    /// container into a frame it does not belong to.</summary>
    private void ClearDecorations()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            if (RowsList.ContainerFromIndex(i) is not ListViewItem container) continue;
            if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) continue;
            foreach (var child in grid.Children.OfType<FrameworkElement>().Where(c => ReferenceEquals(c.Tag, ReviewTag)).ToList())
                grid.Children.Remove(child);
        }
    }

    /// <summary>Draws the two things the build does not carry yet into one row's own free columns, and undoes it
    /// on the next frame: the list recycles its containers, so an added child would otherwise stay for good.</summary>
    private void Decorate(string rowId, string? middle = null, bool openLink = false, bool hideAction = false)
    {
        var index = _rows.ToList().FindIndex(r => r.Id == rowId);
        if (index < 0) return;
        // The row is seeded a moment ago and the list realises its containers on a layout pass, so ask for one
        // before reaching into the template: without this the frame would quietly render undecorated.
        Root.UpdateLayout();
        RowsList.UpdateLayout();
        if (RowsList.ContainerFromIndex(index) is not ListViewItem container)
        {
            Diag.Log("review: no container for " + rowId);
            return;
        }
        if (container.ContentTemplateRoot is not Border border || border.Child is not Grid grid) return;

        if (middle is not null)
        {
            var text = new TextBlock
            {
                Text = middle,
                FontSize = 12,
                LineHeight = 18,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = (Brush)Application.Current.Resources["TextSecondary"],
                Tag = ReviewTag,
            };
            Grid.SetColumn(text, 4);
            Grid.SetColumnSpan(text, 4);
            grid.Children.Add(text);
        }

        if (hideAction)
        {
            foreach (var child in grid.Children)
            {
                if (child is Button b && Grid.GetColumn(b) == 8) b.Visibility = Visibility.Collapsed;
            }
        }

        if (openLink)
        {
            grid.ColumnDefinitions[8].Width = new GridLength(132);
            var button = new Button
            {
                Content = _text["review.openLink"],
                FontSize = 12,
                Height = 24,
                // Wide enough for «افتح اللينك» on one line: a button whose own label is cut argues against itself,
                // and this frame exists to show the label.
                Width = 124,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)Application.Current.Resources["QuietButton"],
                Tag = ReviewTag,
            };
            AutomationProperties.SetName(button, _text["review.openLink"]);
            Grid.SetColumn(button, 8);
            grid.Children.Add(button);
        }
    }

    /// <summary>A failed row whose sentence is the catalogue's own, so the copy pass shows the real string in the
    /// place a person meets it, not a quotation of it.</summary>
    private void SeedReason(string id, string code)
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = id,
            Title = "فيلم 6 ساعات 2026 مترجم",
            Quality = "1080p",
            State = DownloadState.Failed,
            SizeKnown = false,
            StatusKey = "failed",
            ReasonCode = code,
            ReasonArabic = _text.Reason(code, "؟"),
            CanRetry = true,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }

    /// <summary>The last frame: the same row twice, once with the button and once without, and the question.</summary>
    private void SeedQuestion()
    {
        SeedNeedsPerson("a");
        SeedNeedsPerson("b");
        Root.UpdateLayout();
        Decorate("a", openLink: true);
        Decorate("b", hideAction: true);
    }

    private void SeedNeedsPerson(string id)
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = id,
            Title = "مسلسل Clayface الموسم الأول الحلقة 2",
            Quality = "720p",
            State = DownloadState.Paused,
            // A real size, so the frame shows the row and not the unknown-size placeholder cut off in a column.
            SizeKnown = true,
            TotalBytes = 1_610_612_736,
            StatusKey = "paused",
            // The engine's own code. The frames have to photograph the row the app actually paints, and the row keys
            // its colour and its actions off this string: with anything else the frame shows a retry press and a red
            // sentence, which is the state this whole change removed.
            ReasonCode = "needs_the_person",
            // The Arabic sentence for this code lives in the engine catalogue, not this one, so asking the indexer for
            // it would paint the key itself. Reason() falls back to the sentence handed to it, which is the same words.
            ReasonArabic = _text.Reason("needs_the_person", _text["review.needsPerson"]),
            CanPause = false,
            CanResume = false,
            CanRetry = false,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }

    private void SeedExtraction()
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "e1",
            Title = "فيلم Clayface 2026 مترجم",
            Quality = "1080p",
            State = DownloadState.Running,
            SizeKnown = false,
            StatusKey = "connecting",
            BytesDone = 0,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }

    private void SeedRetry()
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "r1",
            Title = "مسلسل The Reckoning الموسم الثاني الحلقة 7",
            Quality = "480p",
            State = DownloadState.Retrying,
            SizeKnown = false,
            StatusKey = "retrying",
            StatusLine = "إعادة المحاولة بعد 8 ثوان (1 من 5)",
            CanPause = true,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }

    private void SeedDownloading()
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "d1",
            Title = "فيلم Clayface 2026 مترجم",
            Quality = "1080p",
            State = DownloadState.Running,
            TotalBytes = 2_254_857_830,
            BytesDone = 1_395_586_611,
            SizeKnown = true,
            BytesPerSecond = 12_600_000,
            TimeRemaining = TimeSpan.FromSeconds(68),
            Progress = 0.619,
            StatusKey = "downloading",
            CanPause = true,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }

    private void SeedPaused()
    {
        _rows.Add(new DownloadRowVm(new DownloadRow
        {
            Id = "p1",
            Title = "مسلسل Good Daughter الموسم الأول الحلقة 5",
            Quality = "720p",
            State = DownloadState.Paused,
            TotalBytes = 741_294_080,
            BytesDone = 128_849_018,
            SizeKnown = true,
            Progress = 0.1738,
            StatusKey = "paused",
            CanResume = true,
            CanCancel = true,
            Folder = _settings.Folder,
            Attempt = 1,
            MaxAttempts = 5,
        }, _text));
    }
}
