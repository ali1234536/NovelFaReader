using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace EpubReader.Models
{

public class LibraryCardItem : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler PropertyChanged;

	public bool IsCollection { get; set; }

	public string Title { get; set; }

	public string CoverImagePath { get; set; }

	// جلد کوچک‌شده برای نمایش روی کارت با دیکد غیرهمزمان روی ترد پس‌زمینه (بدون قفل شدن رابط کاربری)
	private static readonly object coverCacheLock = new object();
	private static readonly Dictionary<string, ImageSource> coverCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
	private static readonly Queue<string> coverCacheOrder = new Queue<string>();
	private static readonly HashSet<string> missingCovers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private static readonly SemaphoreSlim decodeGate = new SemaphoreSlim(4, 4);
	private const int MaxCachedCovers = 250;
	private const int CoverDecodeWidth = 360;

	private int coverLoadQueued;

	public static void InvalidateCover(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return;
		}
		lock (coverCacheLock)
		{
			coverCache.Remove(path);
			missingCovers.Remove(path);
		}
	}

	public ImageSource CoverImage
	{
		get
		{
			string path = CoverImagePath;
			if (string.IsNullOrEmpty(path))
			{
				return null;
			}
			lock (coverCacheLock)
			{
				ImageSource cached;
				if (coverCache.TryGetValue(path, out cached))
				{
					return cached;
				}
				if (missingCovers.Contains(path))
				{
					return null;
				}
			}
			QueueCoverLoad(path);
			return null;
		}
	}

	private void QueueCoverLoad(string path)
	{
		if (Interlocked.CompareExchange(ref coverLoadQueued, 1, 0) != 0)
		{
			return;
		}
		Task.Run(() =>
		{
			decodeGate.Wait();
			ImageSource loaded = null;
			try
			{
				loaded = LoadCover(path);
			}
			finally
			{
				decodeGate.Release();
			}
			lock (coverCacheLock)
			{
				if (loaded != null)
				{
					while (coverCache.Count >= MaxCachedCovers && coverCacheOrder.Count > 0)
					{
						string oldest = coverCacheOrder.Dequeue();
						coverCache.Remove(oldest);
					}
					if (!coverCache.ContainsKey(path))
					{
						coverCacheOrder.Enqueue(path);
					}
					coverCache[path] = loaded;
				}
				else
				{
					missingCovers.Add(path);
				}
			}
			if (loaded != null)
			{
				Application app = Application.Current;
				if (app != null && !app.Dispatcher.HasShutdownStarted)
				{
					app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
					{
						PropertyChangedEventHandler handler = PropertyChanged;
						if (handler != null)
						{
							handler(this, new PropertyChangedEventArgs("CoverImage"));
						}
					}));
				}
			}
		});
	}

	private static ImageSource LoadCover(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return null;
			}
			BitmapImage bmp = new BitmapImage();
			bmp.BeginInit();
			bmp.CacheOption = BitmapCacheOption.OnLoad;
			bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
			bmp.DecodePixelWidth = CoverDecodeWidth;
			bmp.UriSource = new Uri(path, UriKind.Absolute);
			bmp.EndInit();
			bmp.Freeze();
			return bmp;
		}
		catch
		{
			return null;
		}
	}

	public string SubtitleText { get; set; }

	public string ProgressText { get; set; }

	public double ProgressPercent { get; set; }

	public Book SingleBook { get; set; }

	public string CollectionName { get; set; }

	public List<Book> CollectionBooks { get; set; }

	public Visibility CollectionBadgeVisibility => (!IsCollection) ? Visibility.Collapsed : Visibility.Visible;

	public bool IsCompleted { get; set; }

	// گاز روی جلدِ کتاب‌های تمام‌شده (فقط توی تم شکم‌پرستی دیده می‌شه؛ کتاب تکی، نه مجموعه)
	public Visibility BiteVisibility => (!IsCollection && IsCompleted) ? Visibility.Visible : Visibility.Collapsed;

	public bool IsFavorite { get; set; }

	public Visibility FavoriteVisibility => IsFavorite ? Visibility.Visible : Visibility.Collapsed;

	public string PercentText { get; set; }

	public Visibility ProgressVisibility => string.IsNullOrEmpty(ProgressText) ? Visibility.Collapsed : Visibility.Visible;
}
}
