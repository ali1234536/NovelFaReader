using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using EpubReader.Services;

namespace EpubReader
{

// «نشانک‌ها و هایلایت‌ها»ی کتاب: کلیک روی هر مورد، دقیقاً می‌بره همون جای متن
public sealed class MarksWindow : Window
{
	private readonly string bookId;
	private readonly Action<int, int> go;
	private readonly StackPanel list = new StackPanel();
	private readonly StackPanel tabs = new StackPanel();
	private bool showBookmarks = true;
	private bool highlightsChanged;
	private int goIdx = -1;
	private int goOff;

	private MarksWindow(string bookId, string bookTitle, Action<int, int> go)
	{
		this.bookId = bookId;
		this.go = go;
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ResizeMode = ResizeMode.NoResize;
		ShowInTaskbar = false;
		Width = 520;
		Height = 620;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		FlowDirection = Loc.Flow;
		Title = Loc.T("نشانک‌ها و هایلایت‌ها");

		Border frame = new Border();
		frame.Margin = new Thickness(16.0);
		frame.CornerRadius = new CornerRadius(14.0);
		frame.BorderThickness = new Thickness(1.0);
		frame.SetResourceReference(Border.BackgroundProperty, "BgDark");
		frame.SetResourceReference(Border.BorderBrushProperty, "BorderColor");
		DropShadowEffect shadow = new DropShadowEffect();
		shadow.BlurRadius = 12.0;
		shadow.ShadowDepth = 2.0;
		shadow.Opacity = 0.36;
		if (shadow.CanFreeze) { shadow.Freeze(); }
		frame.Effect = shadow;
		frame.MouseLeftButtonDown += (object s, MouseButtonEventArgs e) =>
		{
			try
			{
				if (e.OriginalSource is Border || e.OriginalSource is TextBlock)
				{
					DragMove();
				}
			}
			catch
			{
			}
		};

		DockPanel root = new DockPanel();
		root.Margin = new Thickness(20.0);

		StackPanel header = new StackPanel();
		DockPanel.SetDock(header, Dock.Top);
		header.Children.Add(Text(Loc.T("نشانک‌ها و هایلایت‌ها"), 16.0, FontWeights.Bold, "TextColor", new Thickness(0.0, 0.0, 0.0, 4.0)));
		header.Children.Add(Text(bookTitle ?? "", 12.0, FontWeights.Normal, "TextMuted", new Thickness(0.0, 0.0, 0.0, 10.0)));
		tabs.Orientation = Orientation.Horizontal;
		tabs.Margin = new Thickness(0.0, 0.0, 0.0, 10.0);
		header.Children.Add(tabs);
		root.Children.Add(header);

		Button close = new Button();
		close.Content = Loc.T("بستن");
		close.Width = 120.0;
		close.Margin = new Thickness(0.0, 12.0, 0.0, 0.0);
		close.HorizontalAlignment = HorizontalAlignment.Center;
		close.IsCancel = true;
		close.Style = (Style)Application.Current.FindResource("ModernButton");
		close.Click += (object s, RoutedEventArgs e) => { Close(); };
		DockPanel.SetDock(close, Dock.Bottom);
		root.Children.Add(close);

		ScrollViewer sv = new ScrollViewer();
		sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
		sv.Content = list;
		root.Children.Add(sv);

		frame.Child = root;
		Content = frame;
		Rebuild();
	}

	private void Rebuild()
	{
		tabs.Children.Clear();
		tabs.Children.Add(TabButton(Loc.T("نشانک‌ها"), showBookmarks, () => { showBookmarks = true; Rebuild(); }));
		tabs.Children.Add(TabButton(Loc.T("هایلایت‌ها"), !showBookmarks, () => { showBookmarks = false; Rebuild(); }));
		list.Children.Clear();
		if (showBookmarks)
		{
			List<BookmarkItem> items = MarkStore.LoadBookmarks(bookId);
			if (items.Count == 0)
			{
				list.Children.Add(Text(Loc.T("هنوز نشانکی نداری. توی صفحه‌ی کتاب کلید B رو بزن."), 12.5, FontWeights.Normal, "TextMuted", new Thickness(0.0, 20.0, 0.0, 0.0)));
				return;
			}
			items.Sort((BookmarkItem a, BookmarkItem b) => a.Idx != b.Idx ? a.Idx.CompareTo(b.Idx) : a.Off.CompareTo(b.Off));
			foreach (BookmarkItem b in items)
			{
				BookmarkItem bm = b;
				list.Children.Add(MakeCard(null, bm.Snippet, bm.Chapter + " · " + bm.Date, () => { goIdx = bm.Idx; goOff = bm.Off; Close(); }, () =>
				{
					List<BookmarkItem> all = MarkStore.LoadBookmarks(bookId);
					all.RemoveAll((BookmarkItem x) => x.Idx == bm.Idx && x.Off == bm.Off);
					MarkStore.SaveBookmarks(bookId, all);
					Rebuild();
				}));
			}
		}
		else
		{
			List<HighlightItem> items = MarkStore.LoadHighlights(bookId);
			if (items.Count == 0)
			{
				list.Children.Add(Text(Loc.T("هنوز هایلایتی نداری. متن رو انتخاب کن و یکی از رنگ‌ها رو بزن."), 12.5, FontWeights.Normal, "TextMuted", new Thickness(0.0, 20.0, 0.0, 0.0)));
				return;
			}
			items.Sort((HighlightItem a, HighlightItem b) => a.Idx != b.Idx ? a.Idx.CompareTo(b.Idx) : a.S.CompareTo(b.S));
			foreach (HighlightItem h in items)
			{
				HighlightItem hl = h;
				Brush color = Brushes.Gold;
				try
				{
					color = (Brush)new BrushConverter().ConvertFromString(hl.Color);
				}
				catch
				{
				}
				list.Children.Add(MakeCard(color, hl.Text, hl.Chapter + " · " + hl.Date, () => { goIdx = hl.Idx; goOff = hl.S; Close(); }, () =>
				{
					MarkStore.RemoveHighlight(bookId, hl.Id);
					highlightsChanged = true;
					Rebuild();
				}));
			}
		}
	}

	private UIElement MakeCard(Brush stripe, string body, string meta, Action open, Action delete)
	{
		Border card = new Border();
		card.CornerRadius = new CornerRadius(10.0);
		card.Padding = new Thickness(12.0, 10.0, 12.0, 8.0);
		card.Margin = new Thickness(0.0, 0.0, 0.0, 8.0);
		card.BorderThickness = new Thickness(1.0);
		card.Cursor = Cursors.Hand;
		card.SetResourceReference(Border.BackgroundProperty, "BgCard");
		card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");
		DockPanel dp = new DockPanel();
		if (stripe != null)
		{
			Border bar = new Border();
			bar.Width = 5.0;
			bar.CornerRadius = new CornerRadius(3.0);
			bar.Background = stripe;
			bar.Margin = new Thickness(0.0, 0.0, 0.0, 0.0);
			DockPanel.SetDock(bar, Dock.Right);
			dp.Children.Add(bar);
		}
		StackPanel sp = new StackPanel();
		sp.Margin = new Thickness(stripe != null ? 0.0 : 0.0, 0.0, stripe != null ? 10.0 : 0.0, 0.0);
		TextBlock t = Text(string.IsNullOrEmpty(body) ? Loc.T("(بدون متن)") : body, 13.0, FontWeights.Normal, "TextColor", new Thickness(0.0, 0.0, 0.0, 6.0));
		t.TextWrapping = TextWrapping.Wrap;
		sp.Children.Add(t);
		sp.Children.Add(Text(meta, 11.0, FontWeights.Normal, "AccentColor", new Thickness(0.0, 0.0, 0.0, 4.0)));
		StackPanel row = new StackPanel();
		row.Orientation = Orientation.Horizontal;
		row.Children.Add(Link(Loc.T("رفتن"), open));
		row.Children.Add(Link(Loc.T("حذف"), delete));
		sp.Children.Add(row);
		dp.Children.Add(sp);
		card.Child = dp;
		card.MouseLeftButtonUp += (object s, MouseButtonEventArgs e) =>
		{
			if (!(e.OriginalSource is TextBlock) || ((TextBlock)e.OriginalSource).Cursor != Cursors.Hand)
			{
				open();
			}
		};
		return card;
	}

	private static Button TabButton(string label, bool active, Action act)
	{
		Button b = new Button();
		b.Content = label;
		b.Padding = new Thickness(16.0, 6.0, 16.0, 6.0);
		b.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
		b.Cursor = Cursors.Hand;
		b.Style = (Style)Application.Current.FindResource(active ? "ModernButton" : "SoftButton");
		b.Click += (object s, RoutedEventArgs e) => { act(); };
		return b;
	}

	private static TextBlock Link(string label, Action act)
	{
		TextBlock tb = Text(label, 11.5, FontWeights.SemiBold, "TextMuted", new Thickness(0.0, 0.0, 14.0, 0.0));
		tb.Cursor = Cursors.Hand;
		tb.MouseEnter += (object s, MouseEventArgs e) => { tb.SetResourceReference(TextBlock.ForegroundProperty, "AccentColor"); };
		tb.MouseLeave += (object s, MouseEventArgs e) => { tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); };
		tb.MouseLeftButtonUp += (object s, MouseButtonEventArgs e) => { e.Handled = true; act(); };
		return tb;
	}

	private static TextBlock Text(string text, double size, FontWeight weight, string brushKey, Thickness margin)
	{
		TextBlock tb = new TextBlock();
		tb.Text = text;
		tb.FontSize = size;
		tb.FontWeight = weight;
		tb.Margin = margin;
		tb.TextWrapping = TextWrapping.Wrap;
		tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
		return tb;
	}

	// onHighlightsChanged: اگه توی پنجره هایلایتی حذف شد، صفحه‌ی باز باید دوباره هایلایت‌ها رو بخونه
	public static void ShowFor(Window owner, string bookId, string bookTitle, Action<int, int> go, Action onHighlightsChanged)
	{
		MarksWindow w = new MarksWindow(bookId, bookTitle, go);
		if (owner != null && owner.IsVisible)
		{
			w.Owner = owner;
		}
		else
		{
			w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
		}
		w.ShowDialog();
		if (w.highlightsChanged && onHighlightsChanged != null)
		{
			onHighlightsChanged();
		}
		if (w.goIdx >= 0 && go != null)
		{
			go(w.goIdx, w.goOff);
		}
	}
}
}
