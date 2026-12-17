using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Happy.Desktop;

namespace Happy.Tests;

internal static partial class Tests
{
    static void TestMotion()
    {
        // Keep the WPF dispatcher isolated from the networking tests.
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                CheckTransitions();
                result.SetResult();
            }
            catch (Exception error)
            {
                result.SetException(error);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        result.Task.GetAwaiter().GetResult();
    }

    static void CheckTransitions()
    {
        // An invisible presentation source gives WPF a rendering clock.
        using var source = new HwndSource(
            new HwndSourceParameters("Motion test", 120, 80) { WindowStyle = 0 }
        );
        var row = new Border { Height = 40 };
        var body = new StackPanel { Children = { row } };
        var arrow = new RotateTransform();
        source.RootVisual = new StackPanel { Children = { body } };
        body.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Expect(body.IsLoaded, "exercise disclosures after loading");
        for (int i = 0; i < 3; i++)
        {
            Motion.Disclose(body, false, arrow);
            body.UpdateLayout();
            Expect(
                body.Visibility == Visibility.Collapsed
                    && arrow.Angle == 0
                    && !arrow.HasAnimatedProperties,
                "collapse and reset the arrow immediately"
            );
            Motion.Disclose(body, true, arrow);
            body.UpdateLayout();
            Expect(
                body.IsVisible
                    && body.DesiredSize.Height == 40
                    && body.Children[0] == row
                    && double.IsNaN(body.Height)
                    && arrow.Angle == 90
                    && !arrow.HasAnimatedProperties,
                "reopen at full height in one layout pass with the existing rows"
            );
        }
        bool opened = false;
        var frame = new DispatcherFrame();
        Motion.Play(
            body,
            FrameworkElement.HeightProperty,
            Motion.Transition(40, 0),
            body.Children.Clear
        );
        Motion.Play(body, FrameworkElement.HeightProperty, Motion.Transition(20, 40), () =>
        {
            opened = true;
            frame.Continue = false;
        });
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timeout.Tick += (_, _) => frame.Continue = false;
        timeout.Start();
        Dispatcher.PushFrame(frame);
        timeout.Stop();
        Expect(opened, "replacement transition completes");
        Expect(body.Children.Count == 1, "an interrupted close cannot clear reopened rows");
        CheckScrolling(source);
        CheckAccentPicker(source);
        CheckButtonActivation();
        CheckBorders(source);
        CheckFonts(source);
        CheckCountryFlags();
        CheckAbout();
        CheckDomainFilter(source);
        CheckPageScroll(source);
        CheckRuleRows(source);
        CheckLanguage(source);
        CheckGameFocus(source);
    }

    static void CheckGameFocus(HwndSource source)
    {
        var cues = new FocusCues();
        var owner = new Window();
        var editor = new Button();
        var overlay = new Border { Focusable = true };
        _ = new SublevelHost(owner, new Image(), overlay, editor);
        var root = new AdornerDecorator { Child = new Grid { Children = { editor, overlay } } };
        source.RootVisual = root;
        root.UpdateLayout();
        var layer = root.AdornerLayer;
        cues.ShowForKeyboard(editor);
        Expect(
            layer.GetAdorners(editor)?.Length == 1,
            "keyboard navigation outlines editor controls"
        );

        cues.ShowForKeyboard(overlay);
        Expect(layer.GetAdorners(editor) == null, "entering the overlay clears the editor outline");
        Expect(layer.GetAdorners(overlay) == null, "no focus ring while the level loads");

        using var view = new MazeView(owner, (_, _) => { });
        overlay.Child = view;
        root.UpdateLayout();
        cues.ShowForKeyboard(view);
        Expect(
            view.IsVisible && view.Focusable && layer.GetAdorners(view) == null,
            "movement keys leave the focused game unobstructed"
        );

        overlay.Child = null;
        overlay.Visibility = Visibility.Collapsed;
        cues.ShowForKeyboard(editor);
        Expect(
            layer.GetAdorners(editor)?.Length == 1,
            "editor keyboard cues return after the game"
        );
        source.RootVisual = null;
        owner.Close();
    }

    static void CheckRuleRows(HwndSource source)
    {
        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        var section = new StackPanel();
        var viewer = new ScrollViewer { Style = (Style)theme["RuleTable"], Content = section };
        var toggle = new ToggleButton
        {
            Style = (Style)theme["GroupSwitch"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = BorderMetrics.GroupSwitchMargin,
        };
        var header = new Border
        {
            Height = 48,
            Padding = new Thickness(0, 0, BorderMetrics.RuleActionsMinWidth, 0),
            Child = toggle,
        };
        const int count = 500;
        int created = 0;
        var rows = new RuleRows(viewer, count, index =>
        {
            created++;
            return new Border { Height = 32, Tag = index };
        });
        section.Children.Add(header);
        section.Children.Add(rows);
        var page = new Border
        {
            Resources = theme,
            Width = 400,
            Height = 280,
            Child = viewer,
        };
        source.RootVisual = page;
        void Layout()
        {
            page.UpdateLayout();
            page.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            page.UpdateLayout();
        }
        bool Present(int index) => rows.Children.Cast<Border>().Any(row => (int)row.Tag == index);
        Layout();
        var heading = (TextBlock)viewer.Template.FindName("EnabledHeading", viewer);
        var track = (Border)toggle.Template.FindName("Track", toggle);
        Expect(
            Math.Abs(
                heading.TranslatePoint(default, page).X - track.TranslatePoint(default, page).X
            ) < 1,
            "enabled heading starts at the visible switch track"
        );
        Expect(created < 20 && Present(0) && Present(5), "only build the first viewport");
        int initial = created;
        rows.Visibility = Visibility.Collapsed;
        Layout();
        rows.Visibility = Visibility.Visible;
        Layout();
        Expect(
            created == initial && Present(5),
            "reopening the same viewport reuses existing rows"
        );
        viewer.ScrollToVerticalOffset(48 + 32 * 200 + 7);
        Layout();
        Expect(
            viewer.VerticalOffset == 6455 && Present(200) && !Present(0),
            "pixel scroll to a distant rule"
        );
        header.Height = 368;
        Layout();
        Expect(
            Present(190) && viewer.ExtentHeight == count * 32 + 368,
            "account for expanded groups above the viewport"
        );
        viewer.ScrollToBottom();
        Layout();
        Expect(
            Present(count - 1) && rows.Children.Count < 20 && created < 80,
            "reach the last rule with bounded work"
        );
        viewer.ScrollToTop();
        Layout();
        Expect(Present(0) && !Present(count - 1), "release distant rows on return");

        var entries = Enumerable
            .Range(0, count)
            .Select(i => new Rule("Domain", $"example{i}.test", "Direct"))
            .ToArray();
        created = 0;
        var selected = new HashSet<Rule>();
        var members = new RuleItems
        {
            Style = (Style)theme["GroupMembers"],
            ItemsSource = entries,
            MaxHeight = 200,
            CreateRow = rule =>
            {
                created++;
                return new CheckBox { Height = 40, IsChecked = selected.Contains(rule) };
            },
        };
        page.Child = members;
        Layout();
        Expect(created is > 0 and < 20, "group editor realizes visible members only");
        selected.UnionWith(entries);
        members.Items.Refresh();
        Layout();
        CheckBox First() =>
            (CheckBox)
                ((ContentPresenter)members.ItemContainerGenerator.ContainerFromIndex(0)).Content;
        Expect(First().IsChecked == true, "bulk selection updates existing checkboxes");
        members.ItemsSource = entries.TakeLast(1).ToArray();
        Layout();
        Expect(
            First().IsChecked == true && created < 40,
            "bulk selection includes offscreen matches"
        );
        source.RootVisual = null;
    }

    sealed class PressProbe : Button
    {
        public void Hold(bool held) => IsPressed = held;
    }

    static void CheckButtonActivation()
    {
        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        foreach (
            var name in new[] { "Nav", "NavigationFlat", "NavigationButton", "NavigationPrimary" }
        )
        {
            var button = new PressProbe { Style = (Style)theme[name] };
            Expect(button.ClickMode == ClickMode.Press, name + " works before release or movement");
            button.ApplyTemplate();
            var overlay = (Border)button.Template.FindName("Highlight", button);
            var normal = overlay.Background;
            button.Hold(true);
            Expect(overlay.Background == normal, name + " has no lingering press overlay");
            button.Hold(false);
        }
        foreach (var name in new[] { "Primary", "Flat", "BareButton" })
        {
            var button = new Button { Style = (Style)theme[name] };
            Expect(
                button.ClickMode == ClickMode.Release,
                name + " lets the user drag off to cancel"
            );
        }
        // The power button and group headers share a template but commit at different times.
        var bare = new PressProbe { Style = (Style)theme["BareButton"] };
        bare.ApplyTemplate();
        bare.Hold(true);
        Expect(bare.Opacity < 1, "power still shows feedback while waiting for release");
        bare.Hold(false);
        bare.ClickMode = ClickMode.Press;
        bare.Hold(true);
        Expect(bare.Opacity == 1, "disclosure shows the final row immediately");
        bare.Hold(false);

        var toggle = new ToggleButton { Style = (Style)theme["GroupSwitch"] };
        Expect(toggle.ClickMode == ClickMode.Release, "routing changes wait for release");
    }

    static void CheckBorders(HwndSource source)
    {
        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        var panel = new StackPanel { Resources = theme };
        var card = new SmoothBorder { Style = (Style)theme["Card"] };
        var divider = new Border { Style = (Style)theme["Divider"] };
        var check = new CheckBox { IsChecked = true };
        var toggle = new ToggleButton { Style = (Style)theme["GroupSwitch"], IsChecked = true };
        Control[] controls =
        [
            new Button { Content = "Test" },
            new TextBox(),
            new PasswordBox(),
            new ComboBox(),
        ];
        var list = new ListBox();
        panel.Children.Add(list);
        panel.Children.Add(card);
        panel.Children.Add(divider);
        panel.Children.Add(check);
        panel.Children.Add(toggle);
        foreach (var control in controls)
            panel.Children.Add(control);
        source.RootVisual = panel;
        panel.UpdateLayout();

        CheckCorners();
        var none = new Thickness();
        Expect(
            card.BorderThickness == new Thickness(4)
                && list.BorderThickness == card.BorderThickness
                && card.CornerRadius.TopLeft == 24
                && divider.Height == 4,
            "cards have a 24 px outer radius and four-unit frame and dividers"
        );
        foreach (var control in controls)
        {
            control.ApplyTemplate();
            Expect(control.BorderThickness == none, $"borderless {control.GetType().Name}");
        }
        var select = (ComboBox)controls[3];
        var named = new ComboBox { Style = (Style)theme["NamedChoice"] };
        panel.Children.Add(named);
        panel.UpdateLayout();
        foreach (var field in new[] { select, named })
        {
            field.ApplyTemplate();
            Expect(
                field.Template == select.Template,
                "named and default selectors share their template"
            );
            var popup = (Popup)field.Template.FindName("PART_Popup", field);
            Expect(
                popup.PopupAnimation == PopupAnimation.None,
                "dropdown appears without system animation"
            );
            var host = (Decorator)popup.Child;
            var frame = (SmoothBorder)host.Child;
            host.Measure(new Size(320, 500));
            host.Arrange(new Rect(host.DesiredSize));
            var bounds = frame
                .TransformToAncestor(host)
                .TransformBounds(new Rect(frame.RenderSize));
            Expect(
                bounds.Top == BorderMetrics.RelatedGap
                    && host.ActualHeight - bounds.Bottom == BorderMetrics.RelatedGap
                    && bounds.Left == 0
                    && bounds.Width == host.ActualWidth,
                "dropdown clears the trigger on either side and keeps both edges aligned"
            );
        }
        var pad = (Border)controls[0].Template.FindName("Pad", controls[0]);
        Expect(
            pad is SmoothBorder && pad.BorderThickness == none && pad.CornerRadius.TopLeft == 12,
            "rounded button fill"
        );
        var box = (Border)BorderMetrics.OutlineTarget(check);
        var mark = (System.Windows.Shapes.Path)check.Template.FindName("Mark", check);
        var ink = mark.TransformToAncestor(box)
            .TransformBounds(VisualTreeHelper.GetContentBounds(mark));
        Expect(
            mark.IsVisible
                && Math.Abs(ink.Left - (box.ActualWidth - ink.Right)) < .1
                && Math.Abs(ink.Top - (box.ActualHeight - ink.Bottom)) <= 1.1
                && mark.StrokeStartLineCap == PenLineCap.Round
                && mark.StrokeEndLineCap == PenLineCap.Round,
            "center the visible checkmark with room for the lower join"
        );
        check.IsChecked = false;
        panel.UpdateLayout();
        Expect(
            !mark.IsVisible && box.ActualWidth == 22 && box.ActualHeight == 22,
            "unchecking hides the mark without resizing the box"
        );
        check.Width = 175;
        check.Content = "При обновлении отправлять ID устройства для этого провайдера";
        panel.UpdateLayout();
        Expect(
            check.ActualHeight > box.ActualHeight && box.ActualWidth == 22,
            "long checkbox labels wrap beside the glyph"
        );
        var track = (Border)toggle.Template.FindName("Track", toggle);
        Expect(
            box is SmoothBorder && box.BorderThickness == none && box.Width >= 22,
            "borderless checkbox leaves space for the mark"
        );
        Expect(
            track.BorderThickness == none && track.CornerRadius.TopLeft == track.Height / 2,
            "borderless pill switch"
        );
        source.RootVisual = null;
    }

    static void CheckCorners()
    {
        var bounds = new Rect(0, 0, 200, 100);
        var outer = SmoothBorder.Outline(bounds, 24);
        var inner = SmoothBorder.Outline(bounds, 24, 4);
        Expect(
            outer.Bounds == bounds && inner.Bounds == Rect.Inflate(bounds, -4, -4),
            "continuous corners preserve frame dimensions"
        );
        // A circular corner of radius 24 misses (6.5, 6.5). A square fills (5, 5).
        foreach (double x in new[] { 0d, bounds.Width })
        foreach (double y in new[] { 0d, bounds.Height })
        {
            Point AlongDiagonal(double offset) => new(Math.Abs(x - offset), Math.Abs(y - offset));
            Expect(
                !outer.FillContains(AlongDiagonal(5)) && outer.FillContains(AlongDiagonal(6.5)),
                "all four corners ease into a squircle"
            );
            double edge = 6 + 4 / Math.Sqrt(2);
            Expect(
                !inner.FillContains(AlongDiagonal(edge - .25))
                    && inner.FillContains(AlongDiagonal(edge + .25)),
                "the inner clip stays four units inside the diagonal"
            );
        }
        var sample = new SmoothBorder
        {
            CornerRadius = BorderMetrics.ControlCorner,
            BorderThickness = BorderMetrics.All,
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
            Background = Brushes.Orange,
        };
        sample.Measure(new Size(38, 36));
        sample.Arrange(new Rect(0, 0, 38, 36));
        var image = new RenderTargetBitmap(38, 36, 96, 96, PixelFormats.Pbgra32);
        image.Render(sample);
        var strip = new byte[5 * 4];
        image.CopyPixels(new Int32Rect(0, 18, 5, 1), strip, strip.Length, 0);
        Expect(
            strip[3] == 64 && strip[15] == 64 && strip[19] == 255,
            "the accent fill never shows through the inner half of a translucent frame"
        );

        var small = SmoothBorder.Outline(new Rect(0, 0, 22, 22), 12);
        Expect(
            small.FillContains(new Point(11, .5)) && !small.FillContains(new Point(1, 1)),
            "small controls keep a flat midpoint and clear corners"
        );
        Expect(
            SmoothBorder.Outline(new Rect(0, 0, 3, 50), 12, 2).IsEmpty(),
            "collapsed frames cannot invert their corners"
        );
    }

    static void CheckAbout()
    {
        var build = EditorVersion.Parse("1.2.3-preview+0123abcdef456789");
        Expect(
            build.Report == "Happy 1.2.3-preview (0123abc) · Windows x64",
            "copy a short version and revision for support"
        );
        Expect(
            EditorVersion.Parse("1.2.3").Report == "Happy 1.2.3 · Windows x64",
            "a build without source metadata has no dangling label"
        );
        foreach (var font in new[] { "CalSans", "Inter", "JetBrainsMono" })
            Expect(
                Shell
                    .LicenseText($"Fonts/{font}-OFL.txt")
                    .Contains("OPEN FONT LICENSE", StringComparison.OrdinalIgnoreCase),
                "embedded license for " + font
            );
    }

    static void CheckFonts(HwndSource source)
    {
        static IEnumerable<GlyphRun> Runs(Drawing drawing)
        {
            if (drawing is GlyphRunDrawing text)
                yield return text.GlyphRun;
            if (drawing is DrawingGroup group)
                foreach (var child in group.Children)
                foreach (var run in Runs(child))
                    yield return run;
        }

        // A valid FontFamily can still resolve to a system fallback. Verify
        // the face WPF drew, including its assembly, for each embedded weight.
        void CheckFace(FontFamily family, FontWeight weight, string file, string sample)
        {
            var text = new TextBlock
            {
                FontFamily = family,
                FontWeight = weight,
                Text = sample,
            };
            source.RootVisual = text;
            text.UpdateLayout();
            var runs = Runs(VisualTreeHelper.GetDrawing(text)).ToArray();
            Expect(
                runs.Length > 0
                    && runs.All(run =>
                        run.GlyphTypeface.FontUri.AbsoluteUri.EndsWith(
                            "/Happy;component/Fonts/" + file + ".ttf",
                            StringComparison.OrdinalIgnoreCase
                        ) && !run.GlyphIndices.Contains((ushort)0)
                    ),
                $"render with embedded {file}"
            );
        }

        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        var windowStyle = new ContentControl { Style = (Style)theme["Typography"] };
        Expect(
            windowStyle.FontFamily == AppFonts.Body
                && TextOptions.GetTextFormattingMode(windowStyle) == TextFormattingMode.Ideal
                && TextOptions.GetTextHintingMode(windowStyle) == TextHintingMode.Animated
                && TextOptions.GetTextRenderingMode(windowStyle) == TextRenderingMode.Grayscale,
            "shared window and dialog typography keeps smooth Cal Sans outlines"
        );
        CheckFace(AppFonts.Body, FontWeights.Normal, "CalSansTextUI-Regular", "Settings");
        CheckFace(AppFonts.Body, FontWeights.SemiBold, "CalSansTextUI-SemiBold", "Add rule");
        CheckFace(AppFonts.Heading, FontWeights.SemiBold, "CalSans-SemiBold", "Tools");
        CheckFace(AppFonts.Technical, FontWeights.Normal, "JetBrainsMono-Regular", "192.0.2.1");
        CheckFace(AppFonts.Technical, FontWeights.SemiBold, "JetBrainsMono-SemiBold", "пример.рф");

        CheckFace(AppFonts.UserText, FontWeights.Normal, "Inter-Regular", "Example Москва");
        CheckFace(AppFonts.UserText, FontWeights.Bold, "Inter-Bold", "100∞");
        CheckFace(
            AppFonts.UserText,
            FontWeights.SemiBold,
            "Inter-SemiBold",
            "Amsterdam Нидерланды"
        );
        CheckFace(AppFonts.Body, FontWeights.Normal, "Inter-Regular", "Москва");

        var label = new TextBlock { FontFamily = AppFonts.Body };
        foreach (
            string prefix in new[] { "", "Source\n", "Exact host matches ", "Exact host matches " }
        )
        {
            AppFonts.SetValue(label, prefix, "example.org", "   ·   saved");
            Expect(
                label.Text == prefix + "example.org   ·   saved"
                    && label
                        .Inlines.OfType<Run>()
                        .Any(run =>
                            run.Text == "example.org" && run.FontFamily == AppFonts.Technical
                        ),
                "mixed text preserves the full label and styles only the value"
            );
        }
        AppFonts.SetText(
            label,
            ("Example Москва", AppFonts.UserText),
            (" matches ", AppFonts.Body),
            ("example.org", AppFonts.Technical),
            (" · My list", AppFonts.UserText)
        );
        Expect(
            label.Text == "Example Москва matches example.org · My list"
                && label
                    .Inlines.OfType<Run>()
                    .Select(run => run.FontFamily)
                    .SequenceEqual(
                        new[]
                        {
                            AppFonts.UserText,
                            AppFonts.Body,
                            AppFonts.Technical,
                            AppFonts.UserText,
                        }
                    ),
            "show a name, interface label, domain and list name in their respective typefaces"
        );
        source.RootVisual = null;
    }

    static void CheckMinimumThumb(ScrollViewer viewer)
    {
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        var thumb = track.Thumb;
        var fill = (Border)BorderMetrics.OutlineTarget(thumb);
        var slot = LayoutInformation.GetLayoutSlot(thumb);
        Expect(
            bar.IsVisible
                && Math.Abs(slot.Height - 24) < 1
                && Math.Abs(fill.ActualHeight - 22) < 1
                && thumb.ActualHeight <= slot.Height + 0.01,
            "long lists reserve the full thumb height without clipping"
        );
    }

    static void CheckDomainFilter(HwndSource source)
    {
        var box = new StackPanel
        {
            Width = 471,
            Resources = new ResourceDictionary
            {
                Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
            },
        };
        TextElement.SetFontSize(box, 14);
        TextElement.SetFontFamily(box, AppFonts.Body);
        var entries = Enumerable.Range(1, 1161).Select(i => $"site{i}.test").ToArray();
        entries[0] = Words.DomainEntry(
            "=" + new string('a', 63) + ".example.test",
            Words.Tr("Covered")
        );
        Shell.ShowEntries(box, entries, 258);
        source.RootVisual = box;
        box.UpdateLayout();
        var frame = (Grid)box.Children[0];
        var input = frame.Children.OfType<TextBox>().Single();
        var hint = frame.Children.OfType<TextBlock>().Single(t => t.Text == "Filter domains");
        var count = frame.Children.OfType<TextBlock>().Single(t => t != hint);
        var caret = input.GetRectFromCharacterIndex(0);
        var start = hint.TranslatePoint(new Point(), input);
        Expect(
            hint.IsVisible
                && Math.Abs(start.X - caret.X) < 1
                && Math.Abs(start.Y - caret.Y) < 1
                && start.Y + hint.ActualHeight < input.ActualHeight
                && !count.IsHitTestVisible,
            "the hint aligns with the caret and the count lets clicks reach the input"
        );
        var results = (Grid)box.Children[1];
        var list = results.Children.OfType<ListBox>().Single();
        var empty = results.Children.OfType<TextBlock>().Single();
        Expect(!empty.IsVisible, "filled lists hide the empty state");
        Expect(
            list.FontFamily == AppFonts.Technical
                && input.FontFamily == AppFonts.UserText
                && hint.FontFamily == AppFonts.Body,
            "domain values use mono, typed searches use Inter and the hint uses Cal Sans"
        );
        var viewer = (ScrollViewer)((Border)VisualTreeHelper.GetChild(list, 0)).Child;
        CheckMinimumThumb(viewer);
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        var thumb = (Border)BorderMetrics.OutlineTarget(track.Thumb);
        var first = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
        var shortRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
        Expect(
            viewer.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed
                && first.ActualWidth <= viewer.ViewportWidth + 1
                && first.ActualHeight > shortRow.ActualHeight,
            "long hostnames wrap beside the vertical scrollbar without a horizontal track or corner"
        );
        var highlight = (Border)VisualTreeHelper.GetChild(first, 0);
        double left = highlight.TranslatePoint(default, list).X;
        double rowEnd = highlight.TranslatePoint(new Point(highlight.ActualWidth, 0), list).X;
        double thumbStart = thumb.TranslatePoint(default, list).X;
        double right = list.ActualWidth - thumbStart - thumb.ActualWidth;
        Expect(
            Math.Abs(left - right) < 1
                && Math.Abs(thumbStart - rowEnd - 4) < 1
                && Math.Abs(left - list.BorderThickness.Left - 4) < 1,
            "list highlights keep 4 px between the frame and the thumb on both sides"
        );
        Expect(
            Math.Abs(track.Thumb.ActualWidth - 10) < 1
                && Math.Abs(thumb.ActualWidth - 6) < 1
                && track.Thumb.InputHitTest(new Point(1, 10)) != null,
            "narrow thumb keeps its full drag target"
        );
        viewer.ScrollToBottom();
        box.UpdateLayout();
        CheckMinimumThumb(viewer);
        input.Text = "example.test";
        box.UpdateLayout();
        Expect(
            list.Items.Count == 1
                && viewer.ComputedHorizontalScrollBarVisibility == Visibility.Collapsed
                && viewer.ComputedVerticalScrollBarVisibility == Visibility.Collapsed,
            "a single long filter result fits after the vertical scrollbar disappears"
        );
        input.Text = "Exact · Covered";
        box.UpdateLayout();
        Expect(list.Items.Count == 1, "domain labels match searches with ordinary spaces");
        input.Text = "no-such-domain";
        box.UpdateLayout();
        Expect(
            empty.IsVisible && list.Items.Count == 0,
            "a filter with no results shows an empty state"
        );
        input.Text = "site99.test";
        box.UpdateLayout();
        Expect(
            !empty.IsVisible && !hint.IsVisible && count.Text == "1" && list.Items.Count == 1,
            "typing replaces the hint"
        );
        input.Clear();
        box.UpdateLayout();
        Expect(hint.IsVisible && list.Items.Count == 1161, "clearing restores the hint and list");
        source.RootVisual = null;
    }

    static void CheckPageScroll(HwndSource source)
    {
        var theme = new ResourceDictionary
        {
            Source = new Uri("/Happy;component/Dark.xaml", UriKind.Relative),
        };
        var content = new SmoothBorder { Height = 40, Style = (Style)theme["Card"] };
        var cards = new CardStack { Style = (Style)theme["PageCards"], Children = { content } };
        var viewer = new ScrollViewer { Style = (Style)theme["PageScroll"], Content = cards };
        var page = new Border
        {
            Resources = theme,
            Width = 280,
            Height = 180,
            Padding = new Thickness(0, 0, 4, 0),
            Child = viewer,
        };
        source.RootVisual = page;
        page.UpdateLayout();
        double width = content.ActualWidth;
        Expect(
            viewer.ComputedVerticalScrollBarVisibility == Visibility.Collapsed,
            "short page hides the scrollbar"
        );
        // Replacing the initial empty state must recalculate the extent without a resize.
        cards.Children.Clear();
        content = new SmoothBorder { Height = 500, Style = (Style)theme["Card"] };
        cards.Children.Add(content);
        page.UpdateLayout();
        viewer.ScrollToVerticalOffset(37);
        page.UpdateLayout();
        Expect(
            viewer.VerticalOffset == 37 && viewer.ViewportHeight == page.ActualHeight,
            "pixel scrolling reaches the window edge independently of the track inset"
        );
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var origin = bar.TranslatePoint(new Point(), page);
        Expect(bar.IsVisible && viewer.VerticalOffset > 0, "long page scrolls");
        Expect(
            Math.Abs(width - content.ActualWidth) < 1 && origin.X >= width + 9,
            "page scrollbar keeps its own gutter"
        );
        Expect(
            origin.Y > 0 && origin.Y + bar.ActualHeight <= page.ActualHeight - 20,
            "scrollbar clears both ends of the page"
        );

        void CheckEnd(FrameworkElement last)
        {
            page.UpdateLayout();
            viewer.ScrollToBottom();
            page.UpdateLayout();
            var edge = last.TranslatePoint(new Point(0, last.ActualHeight), page);
            Expect(Math.Abs(page.ActualHeight - edge.Y - 20) < 1, "20 units below the last card");
        }

        static void CheckGap(FrameworkElement above, FrameworkElement below)
        {
            double gap = below.TranslatePoint(new Point(), above).Y - above.ActualHeight;
            Expect(Math.Abs(gap - 12) < 1, "12 units between populated cards");
        }

        CheckEnd(content);
        var slot = new ContentControl();
        var last = new SmoothBorder { Height = 40, Style = (Style)theme["Card"] };
        cards.Children.Add(slot);
        var nested = new CardStack { Children = { last } };
        cards.Children.Add(nested);
        CheckEnd(last);
        CheckGap(content, last);
        slot.Content = new Border { Height = 30 };
        CheckEnd(last);
        CheckGap(content, slot);
        CheckGap(slot, last);
        nested.Visibility = Visibility.Collapsed;
        CheckEnd(slot);
        content.Height = 50000;
        page.UpdateLayout();
        CheckMinimumThumb(viewer);
        cards.Style = null;
        viewer.Style = (Style)theme["RuleTable"];
        page.UpdateLayout();
        viewer.ScrollToBottom();
        page.UpdateLayout();
        CheckMinimumThumb(viewer);
        var frame = (Border)viewer.Template.FindName("Frame", viewer);
        var frameEnd = frame.TranslatePoint(new Point(0, frame.ActualHeight), page);
        Expect(
            Math.Abs(page.ActualHeight - frameEnd.Y - 20) < 1,
            "same space below the rules table"
        );
        var body = (ScrollContentPresenter)
            viewer.Template.FindName("PART_ScrollContentPresenter", viewer);
        var bottom = body.TranslatePoint(new Point(0, body.ActualHeight), frame);
        Expect(
            Math.Abs(bottom.Y - (frame.ActualHeight - frame.BorderThickness.Bottom)) < 1,
            "the last visible rule meets the bottom frame"
        );
        var interior = (CardInterior)frame.Child;
        var clip = VisualTreeHelper.GetClip(interior);
        double y = interior.ActualHeight - 1;
        Expect(
            clip != null
                && !clip.FillContains(new Point(1, y))
                && clip.FillContains(new Point(40, y)),
            "rule backgrounds reach the edge without covering rounded corners"
        );
        content.Height = 40;
        page.UpdateLayout();
        Expect(
            viewer.ScrollableHeight == 0 && viewer.ActualHeight < page.ActualHeight - 20,
            "a short rules table sizes to its rows"
        );
        source.RootVisual = null;
    }

    static void CheckScrolling(HwndSource source)
    {
        _ = new Application();
        var hover = new Hover();
        var rows = new StackPanel();
        var track = new Border { Background = Brushes.Transparent };
        Hover.SetKind(track, HoverKind.Switch);
        for (int i = 0; i < 6; i++)
        {
            var row = new Border { Height = 32, Background = Brushes.Transparent };
            Hover.SetKind(row, HoverKind.Row);
            rows.Children.Add(row);
        }
        ((Border)rows.Children[0]).Child = track;
        var viewer = new ScrollViewer
        {
            Content = rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        var root = new AdornerDecorator { Child = viewer };
        source.RootVisual = root;
        root.UpdateLayout();
        var point = new Point(8, 8);
        hover.UpdateAt(root, point);
        var layer = AdornerLayer.GetAdornerLayer(rows)!;
        Expect(HighlightFor(rows.Children[0])?.Opacity == 1, "instant hover");
        Expect(layer.GetAdorners(track)?.Length == 1, "nested switch highlights separately");

        // No mouse movement or timer ticks between scroll steps.
        foreach (int index in new[] { 1, 3, 2 })
        {
            viewer.ScrollToVerticalOffset(32 * index);
            root.UpdateLayout();
            hover.UpdateAt(root, point, viewer);
            Expect(
                HighlightFor(rows.Children[index]) is { Opacity: 1, HasAnimatedProperties: false }
                    && rows.Children.Cast<UIElement>().Count(item => HighlightFor(item) != null)
                        == 1,
                "scroll retargets immediately without leaving stale highlights"
            );
        }
        Expect(layer.GetAdorners(track) == null, "no trailing switch highlight");
        hover.UpdateAt(root, new Point(-1, -1), viewer);
        Expect(HighlightFor(rows.Children[2]) == null, "clear highlight outside the list");
        CheckHoverChanges(source, hover);
    }

    static Hover.Highlight? HighlightFor(UIElement item) =>
        AdornerLayer
            .GetAdornerLayer(item)
            ?.GetAdorners(item)
            ?.OfType<Hover.Highlight>()
            .SingleOrDefault();

    static void CheckHoverChanges(HwndSource source, Hover hover)
    {
        var items = new StackPanel { Orientation = Orientation.Horizontal };
        var first = new Border { Background = Brushes.Transparent, Width = 20 };
        var second = new Border { Background = Brushes.Transparent, Width = 20 };
        Hover.SetKind(first, HoverKind.Item);
        Hover.SetKind(second, HoverKind.Item);
        items.Children.Add(first);
        items.Children.Add(second);
        var root = new AdornerDecorator { Child = items };
        source.RootVisual = root;
        root.UpdateLayout();

        static void Leave(UIElement item) =>
            item.RaiseEvent(
                new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = Mouse.MouseLeaveEvent,
                }
            );

        var left = new Point(5, 5);
        var right = new Point(25, 5);
        hover.UpdateAt(root, left);
        Leave(first);
        hover.UpdateAt(root, right);
        Expect(
            HighlightFor(second) is { Opacity: 1, HasAnimatedProperties: false },
            "the next item lights up instantly"
        );
        Expect(
            Motion.Enabled
                ? HighlightFor(first)?.HasAnimatedProperties == true
                : HighlightFor(first) == null,
            "moving between siblings preserves the previous item's exit"
        );
        Leave(second);
        hover.UpdateAt(root, left);
        Expect(
            HighlightFor(first) is { Opacity: 1, HasAnimatedProperties: false },
            "re-entry immediately cancels the fade"
        );
        Expect(Motion.Duration.TimeSpan == TimeSpan.FromMilliseconds(110), "110 ms exit duration");
        if (Motion.Enabled)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, _) => frame.Continue = false;
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        Expect(
            HighlightFor(first)?.Opacity == 1 && HighlightFor(second) == null,
            "only the exited item is removed when its animation completes"
        );
        first.Visibility = Visibility.Collapsed;
        Expect(HighlightFor(first) == null, "hidden items release their highlights");
        source.RootVisual = null;
    }
}
