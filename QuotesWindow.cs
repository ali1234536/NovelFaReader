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

// «نقل‌قول‌ها»: لیست متن‌هایی که از کتاب ذخیره کردی (کپی، ترجمه، حذف)
public sealed class QuotesWindow : Window
{
	private readonly string bookId;
	private readonly string bookTitleText;
	private readonly StackPanel list = new StackPanel();
	private List<QuoteItem> items;

	private QuotesWindow(string bookId, string bookTitle)
	{
		this.bookId = bookId;
		this.bookTitleText = bookTitle ?? "";
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ResizeMode = ResizeMode.NoResize;
		ShowInTaskbar = false;
		Width = 500;
		Height = 600;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		FlowDirection = Loc.Flow;
		Title = Loc.T("نقل‌قول‌ها");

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
				DragMove();
			}
			catch
			{
			}
		};

		DockPanel root = new DockPanel();
		root.Margin = new Thickness(20.0);

		StackPanel header = new StackPanel();
		DockPanel.SetDock(header, Dock.Top);
		header.Children.Add(Text(Loc.T("نقل‌قول‌ها"), 16.0, FontWeights.Bold, "TextColor", new Thickness(0.0, 0.0, 0.0, 4.0)));
		header.Children.Add(Text(bookTitle ?? "", 12.0, FontWeights.Normal, "TextMuted", new Thickness(0.0, 0.0, 0.0, 10.0)));
		root.Children.Add(header);

		Button close = new Button();
		close.Content = Loc.T("بستن");
		close.Width = 120.0;
		close.Margin = new Thickness(6.0, 0.0, 6.0, 0.0);
		close.IsCancel = true;
		close.IsDefault = true;
		close.Style = (Style)Application.Current.FindResource("ModernButton");
		close.Click += (object s, RoutedEventArgs e) => { Close(); };
		Button export = new Button();
		export.Content = Loc.T("خروجی گرفتن");
		export.Width = 140.0;
		export.Margin = new Thickness(6.0, 0.0, 6.0, 0.0);
		export.Style = (Style)Application.Current.FindResource("SoftButton");
		export.Click += (object s, RoutedEventArgs e) => { Export(); };
		StackPanel buttons = new StackPanel();
		buttons.Orientation = Orientation.Horizontal;
		buttons.HorizontalAlignment = HorizontalAlignment.Center;
		buttons.Margin = new Thickness(0.0, 12.0, 0.0, 0.0);
		buttons.Children.Add(export);
		buttons.Children.Add(close);
		DockPanel.SetDock(buttons, Dock.Bottom);
		root.Children.Add(buttons);

		ScrollViewer sv = new ScrollViewer();
		sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
		sv.Content = list;
		root.Children.Add(sv);

		frame.Child = root;
		Content = frame;
		items = QuoteStore.Load(bookId);
		Rebuild();
	}

	// خروجی نقل‌قول‌ها به فایل Markdown یا متن ساده
	private void Export()
	{
		if (items == null || items.Count == 0)
		{
			MessageBox.Show(Loc.T("هنوز نقل‌قولی برای خروجی گرفتن نداری."), Loc.T("نقل‌قول‌ها"), MessageBoxButton.OK, MessageBoxImage.Information);
			return;
		}
		try
		{
			Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog();
			string safe = bookTitleText;
			foreach (char c in System.IO.Path.GetInvalidFileNameChars())
			{
				safe = safe.Replace(c, '_');
			}
			dlg.FileName = (safe.Trim().Length > 0 ? safe.Trim() : "quotes") + " - " + Loc.T("نقل‌قول‌ها");
			dlg.Filter = "Markdown (*.md)|*.md|" + Loc.T("متن ساده") + " (*.txt)|*.txt";
			dlg.DefaultExt = ".md";
			if (dlg.ShowDialog(this) != true)
			{
				return;
			}
			bool md = dlg.FilterIndex == 1 || dlg.FileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
			System.Text.StringBuilder sb = new System.Text.StringBuilder();
			if (md)
			{
				sb.Append("# ").Append(bookTitleText).Append("\r\n\r\n");
			}
			else
			{
				sb.Append(bookTitleText).Append("\r\n").Append(new string('=', Math.Max(3, Math.Min(60, bookTitleText.Length)))).Append("\r\n\r\n");
			}
			foreach (QuoteItem q in items)
			{
				string meta = (string.IsNullOrEmpty(q.Chapter) ? "" : q.Chapter + " · ") + q.Date;
				if (md)
				{
					sb.Append("> ").Append(q.Text.Replace("\r", "").Replace("\n", "\r\n> ")).Append("\r\n\r\n— *").Append(meta).Append("*\r\n\r\n");
				}
				else
				{
					sb.Append("\u201C").Append(q.Text).Append("\u201D\r\n  — ").Append(meta).Append("\r\n\r\n");
				}
			}
			System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
			MessageBox.Show(Loc.T("نقل‌قول‌ها ذخیره شد."), Loc.T("نقل‌قول‌ها"), MessageBoxButton.OK, MessageBoxImage.Information);
		}
		catch (Exception ex)
		{
			MessageBox.Show(ex.Message, Loc.T("نقل‌قول‌ها"), MessageBoxButton.OK, MessageBoxImage.Warning);
		}
	}

	private void Rebuild()
	{
		list.Children.Clear();
		if (items.Count == 0)
		{
			list.Children.Add(Text(Loc.T("هنوز نقل‌قولی ذخیره نکردی. متن رو انتخاب کن و «نقل‌قول» رو بزن."), 12.5, FontWeights.Normal, "TextMuted", new Thickness(0.0, 20.0, 0.0, 0.0)));
			return;
		}
		for (int i = items.Count - 1; i >= 0; i--)
		{
			list.Children.Add(MakeCard(items[i]));
		}
	}

	private UIElement MakeCard(QuoteItem q)
	{
		Border card = new Border();
		card.CornerRadius = new CornerRadius(10.0);
		card.Padding = new Thickness(12.0, 10.0, 12.0, 8.0);
		card.Margin = new Thickness(0.0, 0.0, 0.0, 8.0);
		card.BorderThickness = new Thickness(1.0);
		card.SetResourceReference(Border.BackgroundProperty, "BgCard");
		card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");
		StackPanel sp = new StackPanel();
		TextBlock body = Text(q.Text, 13.0, FontWeights.Normal, "TextColor", new Thickness(0.0, 0.0, 0.0, 6.0));
		body.TextWrapping = TextWrapping.Wrap;
		sp.Children.Add(body);
		string meta = (string.IsNullOrEmpty(q.Chapter) ? "" : q.Chapter + " · ") + q.Date;
		sp.Children.Add(Text(meta, 11.0, FontWeights.Normal, "AccentColor", new Thickness(0.0, 0.0, 0.0, 4.0)));
		StackPanel row = new StackPanel();
		row.Orientation = Orientation.Horizontal;
		row.Children.Add(Link(Loc.T("کپی"), () => { try { Clipboard.SetText(q.Text); } catch { } }));
		row.Children.Add(Link(Loc.T("ترجمه"), () => { ReaderSelect.Translate(q.Text); }));
		row.Children.Add(Link(Loc.T("حذف"), () =>
		{
			items.Remove(q);
			QuoteStore.Save(bookId, items);
			Rebuild();
		}));
		sp.Children.Add(row);
		card.Child = sp;
		return card;
	}

	private static TextBlock Link(string label, Action act)
	{
		TextBlock tb = Text(label, 11.5, FontWeights.SemiBold, "TextMuted", new Thickness(0.0, 0.0, 14.0, 0.0));
		tb.Cursor = Cursors.Hand;
		tb.MouseEnter += (object s, MouseEventArgs e) => { tb.SetResourceReference(TextBlock.ForegroundProperty, "AccentColor"); };
		tb.MouseLeave += (object s, MouseEventArgs e) => { tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted"); };
		tb.MouseLeftButtonUp += (object s, MouseButtonEventArgs e) => { act(); };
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

	public static void ShowFor(Window owner, string bookId, string bookTitle)
	{
		QuotesWindow w = new QuotesWindow(bookId, bookTitle);
		if (owner != null && owner.IsVisible)
		{
			w.Owner = owner;
		}
		else
		{
			w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
		}
		w.ShowDialog();
	}
}
}
