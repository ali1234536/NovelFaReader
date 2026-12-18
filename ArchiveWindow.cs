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

// لیست فایل‌های داخل یک ZIP سند؛ با کلیک روی هر فایل همون انتخاب می‌شه
public sealed class ArchiveWindow : Window
{
	private ArchiveBundle.Entry picked;

	private ArchiveWindow(string title, List<ArchiveBundle.Entry> entries)
	{
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ResizeMode = ResizeMode.NoResize;
		ShowInTaskbar = false;
		Width = 560;
		Height = 620;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		FlowDirection = Loc.Flow;
		Title = Loc.T("فایل‌های داخل ZIP");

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
		header.Children.Add(Text(Loc.T("فایل‌های داخل ZIP"), 16.0, FontWeights.Bold, "TextColor", new Thickness(0.0, 0.0, 0.0, 4.0)));
		header.Children.Add(Text((title ?? "") + " · " + Loc.FN("{0} فایل", entries.Count, entries.Count) + " — " + Loc.T("روی فایلی که می‌خوای کلیک کن"), 12.0, FontWeights.Normal, "TextMuted", new Thickness(0.0, 0.0, 0.0, 10.0)));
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

		StackPanel list = new StackPanel();
		foreach (ArchiveBundle.Entry en in entries)
		{
			list.Children.Add(MakeRow(en));
		}
		ScrollViewer sv = new ScrollViewer();
		sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
		sv.Content = list;
		root.Children.Add(sv);

		frame.Child = root;
		Content = frame;
	}

	private UIElement MakeRow(ArchiveBundle.Entry en)
	{
		Border row = new Border();
		row.CornerRadius = new CornerRadius(10.0);
		row.Padding = new Thickness(12.0, 9.0, 12.0, 9.0);
		row.Margin = new Thickness(0.0, 0.0, 0.0, 6.0);
		row.BorderThickness = new Thickness(1.0);
		row.Cursor = Cursors.Hand;
		row.SetResourceReference(Border.BackgroundProperty, "BgCard");
		row.SetResourceReference(Border.BorderBrushProperty, "BorderColor");

		DockPanel dp = new DockPanel();
		Border badge = new Border();
		badge.CornerRadius = new CornerRadius(6.0);
		badge.Padding = new Thickness(8.0, 3.0, 8.0, 3.0);
		badge.VerticalAlignment = VerticalAlignment.Center;
		badge.Margin = new Thickness(0.0, 0.0, 0.0, 0.0);
		badge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
		TextBlock bt = Text(Label(en.Ext), 11.0, FontWeights.Bold, "AccentColor", new Thickness(0.0));
		bt.TextWrapping = TextWrapping.NoWrap;
		bt.FlowDirection = FlowDirection.LeftToRight;
		badge.Child = bt;
		DockPanel.SetDock(badge, Dock.Right);
		dp.Children.Add(badge);

		StackPanel info = new StackPanel();
		info.Margin = new Thickness(0.0, 0.0, 12.0, 0.0);
		TextBlock name = Text(en.Name, 13.0, FontWeights.SemiBold, "TextColor", new Thickness(0.0));
		name.TextTrimming = TextTrimming.CharacterEllipsis;
		name.TextWrapping = TextWrapping.NoWrap;
		name.ToolTip = en.FullName;
		info.Children.Add(name);
		string meta = Size(en.Length) + (en.Dir.Length > 0 ? " · " + en.Dir : "");
		TextBlock mt = Text(meta, 11.0, FontWeights.Normal, "TextMuted", new Thickness(0.0, 2.0, 0.0, 0.0));
		mt.TextTrimming = TextTrimming.CharacterEllipsis;
		mt.TextWrapping = TextWrapping.NoWrap;
		mt.FlowDirection = FlowDirection.LeftToRight;
		info.Children.Add(mt);
		dp.Children.Add(info);
		row.Child = dp;

		row.MouseEnter += (object s, MouseEventArgs e) => { row.SetResourceReference(Border.BorderBrushProperty, "AccentColor"); };
		row.MouseLeave += (object s, MouseEventArgs e) => { row.SetResourceReference(Border.BorderBrushProperty, "BorderColor"); };
		row.MouseLeftButtonUp += (object s, MouseButtonEventArgs e) =>
		{
			picked = en;
			DialogResult = true;
		};
		return row;
	}

	private static string Label(string ext)
	{
		switch (ext)
		{
			case ".epub": return "EPUB";
			case ".pdf": return "PDF";
			case ".docx": return "DOCX";
			case ".md":
			case ".markdown":
			case ".mdown": return "MD";
			default: return "TXT";
		}
	}

	private static string Size(long bytes)
	{
		if (bytes >= 1024L * 1024L)
		{
			return (bytes / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
		}
		return Math.Max(1, (int)((bytes + 1023) / 1024)) + " KB";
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

	public static ArchiveBundle.Entry Pick(Window owner, string title, List<ArchiveBundle.Entry> entries)
	{
		ArchiveWindow w = new ArchiveWindow(title, entries);
		if (owner != null && owner.IsVisible)
		{
			w.Owner = owner;
		}
		else
		{
			w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
		}
		return w.ShowDialog() == true ? w.picked : null;
	}
}
}
