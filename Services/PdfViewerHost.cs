using System;
using System.IO;
using System.Reflection;
using Microsoft.Web.WebView2.Core;

namespace EpubReader.Services
{

// نمایشگر PDF خود برنامه (pdf.js داخل WebView2): هم‌رنگ تم خوانش، با شماره‌ی صفحه، زوم و حالت شب.
// فایل‌های نمایشگر (viewer.html + pdf.js) داخل exe جاسازی شدن و موقع نیاز توی %AppData%\EpubReaderApp\PdfViewer باز می‌شن
public static class PdfViewerHost
{
	public const string ViewerHost = "pdfview.local";

	public const string DocHost = "pdfdoc.local";

	public const string ComicHost = "comicdoc.local";

	// ده صفحه = یک «واحد» XP (حدود یه بخش کوچیک)
	public const int PagesPerXpUnit = 10;

	private static readonly string[] Files = { "viewer.html", "comic.html", "doc.html", "pdf.min.js", "pdf.worker.min.js" };

	private static string viewerFolder;

	public static string EnsureViewerFolder()
	{
		if (viewerFolder != null && File.Exists(Path.Combine(viewerFolder, "viewer.html")))
		{
			return viewerFolder;
		}
		string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EpubReaderApp", "PdfViewer");
		Directory.CreateDirectory(folder);
		Assembly asm = Assembly.GetExecutingAssembly();
		string[] names = asm.GetManifestResourceNames();
		foreach (string file in Files)
		{
			string resource = null;
			foreach (string n in names)
			{
				if (n.EndsWith("PdfViewer." + file, StringComparison.Ordinal))
				{
					resource = n;
					break;
				}
			}
			if (resource == null)
			{
				throw new FileNotFoundException("PdfViewer resource missing: " + file);
			}
			string dest = Path.Combine(folder, file);
			using (Stream s = asm.GetManifestResourceStream(resource))
			{
				bool same = false;
				if (File.Exists(dest) && new FileInfo(dest).Length == s.Length)
				{
					if (file.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
					{
						byte[] resBytes = new byte[s.Length];
						int read = 0;
						while (read < resBytes.Length)
						{
							int r = s.Read(resBytes, read, resBytes.Length - read);
							if (r <= 0) break;
							read += r;
						}
						byte[] diskBytes = File.ReadAllBytes(dest);
						if (diskBytes.Length == resBytes.Length)
						{
							same = true;
							for (int bi = 0; bi < resBytes.Length; bi++)
							{
								if (diskBytes[bi] != resBytes[bi]) { same = false; break; }
							}
						}
						if (!same)
						{
							File.WriteAllBytes(dest, resBytes);
						}
						continue;
					}
					same = true;
				}
				if (same)
				{
					continue;
				}
				using (FileStream fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
				{
					s.CopyTo(fs);
				}
			}
		}
		// فونت‌های استاندارد و cmapها (برای PDFهایی که فونتشون داخل فایل نیست یا CJK ان) یک‌بار از pdfdata.zip باز می‌شن
		if (!Directory.Exists(Path.Combine(folder, "cmaps")) || !Directory.Exists(Path.Combine(folder, "standard_fonts")))
		{
			string dataRes = null;
			foreach (string n in names)
			{
				if (n.EndsWith("PdfViewer.pdfdata.zip", StringComparison.Ordinal))
				{
					dataRes = n;
					break;
				}
			}
			if (dataRes != null)
			{
				try
				{
					using (Stream zs = asm.GetManifestResourceStream(dataRes))
					using (System.IO.Compression.ZipArchive za = new System.IO.Compression.ZipArchive(zs, System.IO.Compression.ZipArchiveMode.Read))
					{
						foreach (System.IO.Compression.ZipArchiveEntry en in za.Entries)
						{
							if (string.IsNullOrEmpty(en.Name))
							{
								continue;
							}
							string rel = en.FullName.Replace('/', Path.DirectorySeparatorChar);
							string target = Path.GetFullPath(Path.Combine(folder, rel));
							if (!target.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
							{
								continue;
							}
							Directory.CreateDirectory(Path.GetDirectoryName(target));
							using (Stream es = en.Open())
							using (FileStream fs = new FileStream(target, FileMode.Create, FileAccess.Write))
							{
								es.CopyTo(fs);
							}
						}
					}
				}
				catch
				{
					// بدون فونت‌های اضافه هم PDFهای معمولی نمایش داده می‌شن
				}
			}
		}
		viewerFolder = folder;
		return folder;
	}

	// استریم بازه‌ای (Chunked Range Streaming) برای PDFهای خیلی حجیم (۱ تا ۱۰+ گیگابایت) بدون بارگذاری کل فایل در رم
	private sealed class PdfRangeState
	{
		public readonly object Sync = new object();
		public string FilePath;
		public long FileLength;
	}

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, PdfRangeState> pdfStates = new System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, PdfRangeState>();
	private const int MaxPdfRangeChunkBytes = 4 * 1024 * 1024;

	// نگاشت هاست مجازی: صفحه‌ی نمایشگر + پوشه‌ی PDF + استریم بازه‌ای مستقیم از دیسک
	public static void Attach(CoreWebView2 core, string pdfPath)
	{
		string folder = EnsureViewerFolder();
		string fullPdf = Path.GetFullPath(pdfPath);
		long fileLen = 0L;
		try
		{
			fileLen = new FileInfo(fullPdf).Length;
		}
		catch
		{
		}
		PdfRangeState state;
		bool newlyHooked = false;
		if (!pdfStates.TryGetValue(core, out state))
		{
			state = new PdfRangeState();
			pdfStates.Add(core, state);
			newlyHooked = true;
		}
		lock (state.Sync)
		{
			state.FilePath = fullPdf;
			state.FileLength = fileLen;
		}
		if (newlyHooked)
		{
			core.AddWebResourceRequestedFilter("https://" + DocHost + "/*", CoreWebView2WebResourceContext.All);
			core.WebResourceRequested += OnPdfRangeRequest;
		}
		try
		{
			core.ClearVirtualHostNameToFolderMapping(ViewerHost);
			core.ClearVirtualHostNameToFolderMapping(DocHost);
		}
		catch
		{
		}
		core.SetVirtualHostNameToFolderMapping(ViewerHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
		core.SetVirtualHostNameToFolderMapping(DocHost, Path.GetDirectoryName(fullPdf), CoreWebView2HostResourceAccessKind.Allow);
	}

	private static bool TryParseRangeQuery(string query, out long begin, out long end)
	{
		begin = -1L;
		end = -1L;
		if (string.IsNullOrEmpty(query))
		{
			return false;
		}
		string q = query[0] == '?' ? query.Substring(1) : query;
		string[] parts = q.Split('&');
		for (int i = 0; i < parts.Length; i++)
		{
			int eq = parts[i].IndexOf('=');
			if (eq <= 0) continue;
			string k = parts[i].Substring(0, eq);
			string v = parts[i].Substring(eq + 1);
			if (k == "b")
			{
				long.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out begin);
			}
			else if (k == "e")
			{
				long.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out end);
			}
		}
		return begin >= 0L && end > begin;
	}

	private static void OnPdfRangeRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
	{
		try
		{
			CoreWebView2 core = sender as CoreWebView2;
			if (core == null)
			{
				return;
			}
			Uri u;
			if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out u) || !string.Equals(u.Host, DocHost, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			long begin;
			long end;
			if (!TryParseRangeQuery(u.Query, out begin, out end))
			{
				return;
			}
			PdfRangeState state;
			if (!pdfStates.TryGetValue(core, out state))
			{
				return;
			}
			string filePath;
			lock (state.Sync)
			{
				filePath = state.FilePath;
			}
			if (string.IsNullOrEmpty(filePath))
			{
				return;
			}
			CoreWebView2Deferral deferral = e.GetDeferral();
			System.Windows.Threading.Dispatcher ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
			System.Threading.Tasks.Task.Run(() =>
			{
				byte[] chunk = null;
				try
				{
					using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.RandomAccess))
					{
						long len = fs.Length;
						if (begin < len)
						{
							long clampedEnd = end > len ? len : end;
							long req = clampedEnd - begin;
							if (req > MaxPdfRangeChunkBytes)
							{
								req = MaxPdfRangeChunkBytes;
							}
							int count = (int)req;
							byte[] buf = new byte[count];
							fs.Seek(begin, SeekOrigin.Begin);
							int totalRead = 0;
							while (totalRead < count)
							{
								int r = fs.Read(buf, totalRead, count - totalRead);
								if (r <= 0) break;
								totalRead += r;
							}
							if (totalRead == count)
							{
								chunk = buf;
							}
							else
							{
								chunk = new byte[totalRead];
								Buffer.BlockCopy(buf, 0, chunk, 0, totalRead);
							}
						}
						else
						{
							chunk = new byte[0];
						}
					}
				}
				catch
				{
					chunk = null;
				}
				if (ui.HasShutdownStarted || ui.HasShutdownFinished)
				{
					try { deferral.Complete(); } catch { }
					return;
				}
				ui.BeginInvoke(new Action(() =>
				{
					try
					{
						if (chunk != null)
						{
							e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(chunk), 200, "OK", "Content-Type: application/octet-stream\nAccess-Control-Allow-Origin: *\nCache-Control: no-store");
						}
					}
					catch
					{
					}
					finally
					{
						try
						{
							deferral.Complete();
						}
						catch
						{
						}
					}
				}));
			});
		}
		catch
		{
		}
	}

	// نمایشگر کمیک: صفحه‌ها همون عکس‌های باز‌شده‌ی EPUB تبدیل‌شده‌ان (به ترتیب بخش‌ها)
	public static void AttachComic(CoreWebView2 core, string extractRoot)
	{
		string folder = EnsureViewerFolder();
		CloseComic();
		try
		{
			core.ClearVirtualHostNameToFolderMapping(ViewerHost);
			core.ClearVirtualHostNameToFolderMapping(DocHost);
			core.ClearVirtualHostNameToFolderMapping(ComicHost);
		}
		catch
		{
		}
		core.SetVirtualHostNameToFolderMapping(ViewerHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
		core.SetVirtualHostNameToFolderMapping(ComicHost, Path.GetFullPath(extractRoot), CoreWebView2HostResourceAccessKind.Allow);
	}

	// کمیک مستقیم از خود CBZ/ZIP: عکس‌ها بدون استخراج روی دیسک و روی ترد پس‌زمینه (بدون هنگ رابط کاربری) به نمایشگر داده می‌شن
	private static readonly object comicLock = new object();

	private static System.IO.Compression.ZipArchive comicZip;

	private static System.Collections.Generic.List<System.IO.Compression.ZipArchiveEntry> comicEntries;

	private static byte[] comicManifestBytes;

	private static int comicVersion;

	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, object> hookedCores = new System.Runtime.CompilerServices.ConditionalWeakTable<CoreWebView2, object>();

	public static string ComicPageName(int index, string entryName)
	{
		string ext = Path.GetExtension(entryName ?? "");
		return "p" + (index + 1) + (string.IsNullOrEmpty(ext) ? ".jpg" : ext.ToLowerInvariant());
	}

	public static void CloseComic()
	{
		lock (comicLock)
		{
			comicVersion++;
			try
			{
				if (comicZip != null)
				{
					comicZip.Dispose();
				}
			}
			catch
			{
			}
			comicZip = null;
			comicEntries = null;
			comicManifestBytes = null;
		}
	}

	public static void AttachComicZip(CoreWebView2 core, string zipPath, System.Collections.Generic.List<string> names)
	{
		string folder = EnsureViewerFolder();
		CloseComic();
		try
		{
			core.ClearVirtualHostNameToFolderMapping(ViewerHost);
			core.ClearVirtualHostNameToFolderMapping(DocHost);
			core.ClearVirtualHostNameToFolderMapping(ComicHost);
		}
		catch
		{
		}
		core.SetVirtualHostNameToFolderMapping(ViewerHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
		System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(zipPath);
		System.Collections.Generic.Dictionary<string, System.IO.Compression.ZipArchiveEntry> byName = new System.Collections.Generic.Dictionary<string, System.IO.Compression.ZipArchiveEntry>(StringComparer.Ordinal);
		foreach (System.IO.Compression.ZipArchiveEntry e in zip.Entries)
		{
			string n = e.FullName.Replace('\\', '/');
			if (!byName.ContainsKey(n))
			{
				byName[n] = e;
			}
		}
		System.Collections.Generic.List<System.IO.Compression.ZipArchiveEntry> list = new System.Collections.Generic.List<System.IO.Compression.ZipArchiveEntry>();
		foreach (string n in names)
		{
			System.IO.Compression.ZipArchiveEntry en;
			list.Add(byName.TryGetValue(n, out en) ? en : null);
		}
		lock (comicLock)
		{
			comicVersion++;
			comicZip = zip;
			comicEntries = list;
		}
		object marker;
		if (!hookedCores.TryGetValue(core, out marker))
		{
			core.AddWebResourceRequestedFilter("https://" + ComicHost + "/*", CoreWebView2WebResourceContext.All);
			core.WebResourceRequested += OnComicRequest;
			hookedCores.Add(core, new object());
		}
	}

	private static void OnComicRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
	{
		try
		{
			CoreWebView2 core = sender as CoreWebView2;
			if (core == null)
			{
				return;
			}
			Uri u;
			if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out u) || !string.Equals(u.Host, ComicHost, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			string seg = u.AbsolutePath.TrimStart('/');
			if (string.Equals(seg, "__manifest.json", StringComparison.OrdinalIgnoreCase))
			{
				byte[] mbytes;
				lock (comicLock)
				{
					mbytes = comicManifestBytes;
				}
				if (mbytes != null)
				{
					e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(mbytes), 200, "OK", "Content-Type: application/json; charset=utf-8\nAccess-Control-Allow-Origin: *\nCache-Control: no-store");
				}
				return;
			}
			int ver;
			int count;
			lock (comicLock)
			{
				if (comicZip == null || comicEntries == null)
				{
					return;
				}
				ver = comicVersion;
				count = comicEntries.Count;
			}
			int dot = seg.IndexOf('.');
			int idx;
			if (seg.Length < 2 || seg[0] != 'p' || dot < 2 || !int.TryParse(seg.Substring(1, dot - 1), out idx) || idx < 1 || idx > count)
			{
				return;
			}
			string ext = Path.GetExtension(seg).ToLowerInvariant();
			string mime = ext == ".png" ? "image/png" : ext == ".webp" ? "image/webp" : ext == ".gif" ? "image/gif" : ext == ".bmp" ? "image/bmp" : "image/jpeg";
			CoreWebView2Deferral deferral = e.GetDeferral();
			System.Windows.Threading.Dispatcher ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
			System.Threading.Tasks.Task.Run(() =>
			{
				byte[] data = null;
				try
				{
					lock (comicLock)
					{
						if (comicVersion == ver && comicZip != null && comicEntries != null && idx <= comicEntries.Count && comicEntries[idx - 1] != null)
						{
							using (Stream s = comicEntries[idx - 1].Open())
							using (MemoryStream ms = new MemoryStream())
							{
								s.CopyTo(ms);
								data = ms.ToArray();
							}
						}
					}
				}
				catch
				{
					data = null;
				}
				ui.BeginInvoke(new Action(() =>
				{
					try
					{
						if (data != null && data.Length > 0)
						{
							e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(data), 200, "OK", "Content-Type: " + mime + "\nAccess-Control-Allow-Origin: *\nCache-Control: max-age=600");
						}
					}
					catch
					{
					}
					finally
					{
						try
						{
							deferral.Complete();
						}
						catch
						{
						}
					}
				}));
			});
		}
		catch
		{
		}
	}

	private static readonly System.Text.RegularExpressions.Regex ImgSrc = new System.Text.RegularExpressions.Regex("<img\\b[^>]*?\\bsrc\\s*=\\s*[\"']([^\"']+)[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

	// لیست آدرس نسبی صفحه‌ها + شروع هر بخش (عنوان، شماره‌ی صفحه‌ی صفرمبنا)
	public static System.Collections.Generic.List<string> CollectComicPages(string extractRoot, System.Collections.Generic.IList<EpubReader.Models.ChapterItem> chapters, out System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>> starts)
	{
		System.Collections.Generic.List<string> pages = new System.Collections.Generic.List<string>();
		starts = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>();
		string root = Path.GetFullPath(extractRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
		foreach (EpubReader.Models.ChapterItem ch in chapters)
		{
			int before = pages.Count;
			try
			{
				string file = Path.GetFullPath(ch.FilePath);
				string dir = Path.GetDirectoryName(file);
				string html = File.ReadAllText(file);
				foreach (System.Text.RegularExpressions.Match m in ImgSrc.Matches(html))
				{
					string src = m.Groups[1].Value;
					int cut = src.IndexOfAny(new char[] { '?', '#' });
					if (cut >= 0)
					{
						src = src.Substring(0, cut);
					}
					string full = Path.GetFullPath(Path.Combine(dir, Uri.UnescapeDataString(src).Replace('/', Path.DirectorySeparatorChar)));
					if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
					{
						continue;
					}
					string[] parts = full.Substring(root.Length).Split(Path.DirectorySeparatorChar);
					for (int i = 0; i < parts.Length; i++)
					{
						parts[i] = Uri.EscapeDataString(parts[i]);
					}
					pages.Add(string.Join("/", parts));
				}
			}
			catch
			{
			}
			if (pages.Count > before)
			{
				starts.Add(new System.Collections.Generic.KeyValuePair<string, int>(ch.Title ?? "", before));
			}
		}
		return pages;
	}

	public static string BuildDocUrl(string kind, string extractRoot, System.Collections.Generic.IList<EpubReader.Models.ChapterItem> chapters, string bookId, string bg, string fg, bool dark, int page, double zoom)
	{
		string root = Path.GetFullPath(extractRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
		System.Text.StringBuilder d = new System.Text.StringBuilder("{\"c\":[");
		bool first = true;
		foreach (EpubReader.Models.ChapterItem ch in chapters)
		{
			string full = Path.GetFullPath(ch.FilePath);
			if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			string[] parts = full.Substring(root.Length).Split(Path.DirectorySeparatorChar);
			for (int i = 0; i < parts.Length; i++)
			{
				parts[i] = Uri.EscapeDataString(parts[i]);
			}
			if (!first)
			{
				d.Append(',');
			}
			first = false;
			d.Append("{\"f\":").Append(JsonStr(string.Join("/", parts))).Append(",\"t\":").Append(JsonStr(ch.Title ?? "")).Append('}');
		}
		d.Append("]}");
		string docManifestParam = "&d=" + Uri.EscapeDataString(d.ToString());
		try
		{
			File.WriteAllText(Path.Combine(extractRoot, "__manifest.json"), d.ToString(), new System.Text.UTF8Encoding(false));
			docManifestParam = "&m=1";
		}
		catch
		{
		}
		string tl = "{" + "\"zout\":" + JsonStr(Loc.T("کوچک‌کردن متن"))
			+ ",\"zin\":" + JsonStr(Loc.T("بزرگ‌کردن متن"))
			+ ",\"width\":" + JsonStr(Loc.T("عرض ستون متن"))
			+ ",\"lh\":" + JsonStr(Loc.T("فاصله‌ی خط‌ها"))
			+ ",\"ff\":" + JsonStr(Loc.T("فونت با پایه / بدون پایه"))
			+ ",\"find\":" + JsonStr(Loc.T("جستجو (Ctrl+F)"))
			+ ",\"search\":" + JsonStr(Loc.T("جستجو…"))
			+ ",\"none\":" + JsonStr(Loc.T("پیدا نشد"))
			+ ",\"bm\":" + JsonStr(Loc.T("نشانک (B) · لیست: کلیک راست / Shift+B"))
			+ ",\"cp\":" + JsonStr(Loc.T("کپی"))
			+ ",\"qt\":" + JsonStr(Loc.T("نقل‌قول"))
			+ ",\"tr\":" + JsonStr(Loc.T("ترجمه"))
			+ ",\"bmnone\":" + JsonStr(Loc.T("هنوز نشانکی نداری"))
			+ ",\"min\":" + JsonStr(Loc.T("دقیقه")) + "}";
		return "https://" + ViewerHost + "/doc.html?kind=" + Uri.EscapeDataString(kind)
			+ "&base=" + Uri.EscapeDataString("https://" + ComicHost + "/")
			+ docManifestParam
			+ "&id=" + Uri.EscapeDataString(bookId ?? "")
			+ "&bg=" + Uri.EscapeDataString(bg ?? "#1c1c1e")
			+ "&fg=" + Uri.EscapeDataString(fg ?? "#e8e8e8")
			+ "&dark=" + (dark ? "1" : "0")
			+ "&page=" + Math.Max(1, page)
			+ (zoom > 0.3 ? "&zoom=" + zoom.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "")
			+ "&terr=" + Uri.EscapeDataString(Loc.T("این فایل متن قابل‌خوندن نداره."))
			+ "&dg=" + (Loc.IsEnglish ? "en" : "fa")
			+ "&tl=" + Uri.EscapeDataString(tl);
	}

	private static string JsonStr(string s)
	{
		System.Text.StringBuilder sb = new System.Text.StringBuilder("\"");
		foreach (char c in s ?? "")
		{
			if (c == '"' || c == '\\')
			{
				sb.Append('\\').Append(c);
			}
			else if (c < ' ')
			{
				sb.Append(' ');
			}
			else
			{
				sb.Append(c);
			}
		}
		return sb.Append('"').ToString();
	}

	public static string BuildComicUrl(System.Collections.Generic.List<string> pages, System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>> starts, string bookId, string bg, string fg, bool dark, int page, double zoom, string extractRoot = null)
	{
		System.Text.StringBuilder d = new System.Text.StringBuilder("{\"p\":[");
		for (int i = 0; i < pages.Count; i++)
		{
			if (i > 0)
			{
				d.Append(',');
			}
			d.Append(JsonStr(pages[i]));
		}
		d.Append("],\"c\":[");
		for (int i = 0; i < starts.Count; i++)
		{
			if (i > 0)
			{
				d.Append(',');
			}
			d.Append('[').Append(JsonStr(starts[i].Key)).Append(',').Append(starts[i].Value).Append(']');
		}
		d.Append("]}");
		string comicManifestParam = "&d=" + Uri.EscapeDataString(d.ToString());
		try
		{
			if (!string.IsNullOrEmpty(extractRoot) && Directory.Exists(extractRoot))
			{
				File.WriteAllText(Path.Combine(extractRoot, "__manifest.json"), d.ToString(), new System.Text.UTF8Encoding(false));
				comicManifestParam = "&m=1";
			}
			else
			{
				lock (comicLock)
				{
					comicManifestBytes = System.Text.Encoding.UTF8.GetBytes(d.ToString());
				}
				comicManifestParam = "&m=1";
			}
		}
		catch
		{
		}
		string tl = "{" + "\"thumbs\":" + JsonStr(Loc.T("صفحه‌ها (T)"))
			+ ",\"zout\":" + JsonStr(Loc.T("کوچک‌نمایی"))
			+ ",\"zin\":" + JsonStr(Loc.T("بزرگ‌نمایی"))
			+ ",\"fit\":" + JsonStr(Loc.T("اندازه‌ی صفحه / عرض"))
			+ ",\"view\":" + JsonStr(Loc.T("حالت نمایش"))
			+ ",\"rtl\":" + JsonStr(Loc.T("راست‌به‌چپ (مانگا)"))
			+ ",\"gap\":" + JsonStr(Loc.T("فاصله‌ی بین صفحه‌ها"))
			+ ",\"bm\":" + JsonStr(Loc.T("نشانک (B)"))
			+ ",\"vs_title\":" + JsonStr(Loc.T("تنظیمات نمایش"))
			+ ",\"vs_bg\":" + JsonStr(Loc.T("پس‌زمینه"))
			+ ",\"bg_theme\":" + JsonStr(Loc.T("تم برنامه"))
			+ ",\"bg_dark\":" + JsonStr(Loc.T("خاکستری تیره"))
			+ ",\"bg_black\":" + JsonStr(Loc.T("مشکی"))
			+ ",\"bg_white\":" + JsonStr(Loc.T("سفید"))
			+ ",\"vs_img\":" + JsonStr(Loc.T("تصویر"))
			+ ",\"vs_sharpen\":" + JsonStr(Loc.T("تیزکردن تصویر"))
			+ ",\"vs_gray\":" + JsonStr(Loc.T("سیاه‌وسفید"))
			+ ",\"vs_contrast\":" + JsonStr(Loc.T("کنتراست"))
			+ ",\"vs_invert\":" + JsonStr(Loc.T("نگاتیو"))
			+ ",\"vs_sharpen_d\":" + JsonStr(Loc.T("خط‌ها و جزئیات تیزتر و واضح‌تر می‌شن."))
			+ ",\"vs_crop\":" + JsonStr(Loc.T("برش"))
			+ ",\"crop_none\":" + JsonStr(Loc.T("خاموش"))
			+ ",\"crop_auto\":" + JsonStr(Loc.T("حذف حاشیه"))
			+ ",\"crop_manual\":" + JsonStr(Loc.T("برش دستی"))
			+ ",\"pad_h\":" + JsonStr(Loc.T("حاشیه‌ی نگه‌داشته‌شده، افقی"))
			+ ",\"pad_v\":" + JsonStr(Loc.T("حاشیه‌ی نگه‌داشته‌شده، عمودی"))
			+ ",\"crop_set\":" + JsonStr(Loc.T("تعیین ناحیه‌ی برش…"))
			+ ",\"crop_excl\":" + JsonStr(Loc.T("حذف حاشیه و برش دستی با هم روشن نمی‌شن."))
			+ ",\"crop_hint\":" + JsonStr(Loc.T("گوشه رو بکش تا اندازه عوض بشه، داخلش رو بکش تا جابه‌جا بشه"))
			+ ",\"crop_reset\":" + JsonStr(Loc.T("بازنشانی"))
			+ ",\"crop_cancel\":" + JsonStr(Loc.T("لغو"))
			+ ",\"crop_apply\":" + JsonStr(Loc.T("اعمال"))
			+ ",\"m_scroll\":" + JsonStr(Loc.T("پیوسته"))
			+ ",\"m_single\":" + JsonStr(Loc.T("تک‌صفحه"))
			+ ",\"m_spread\":" + JsonStr(Loc.T("دوصفحه")) + "}";
		return "https://" + ViewerHost + "/comic.html?base=" + Uri.EscapeDataString("https://" + ComicHost + "/")
			+ comicManifestParam
			+ "&id=" + Uri.EscapeDataString(bookId ?? "")
			+ "&bg=" + Uri.EscapeDataString(bg ?? "#1c1c1e")
			+ "&fg=" + Uri.EscapeDataString(fg ?? "#e8e8e8")
			+ "&dark=" + (dark ? "1" : "0")
			+ "&page=" + Math.Max(1, page)
			+ (zoom > 0.3 ? "&zoom=" + zoom.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "")
			+ "&terr=" + Uri.EscapeDataString(Loc.T("صفحه‌ای پیدا نشد"))
			+ "&dg=" + (Loc.IsEnglish ? "en" : "fa")
			+ "&tl=" + Uri.EscapeDataString(tl);
	}

	public static string BuildUrl(string pdfPath, string bg, string fg, bool dark, int page, double zoom = 0, bool wantCover = false, bool picked = false)
	{
		string docUrl = "https://" + DocHost + "/" + Uri.EscapeDataString(Path.GetFileName(pdfPath));
		long fileSize = 0L;
		try
		{
			fileSize = new FileInfo(pdfPath).Length;
		}
		catch
		{
		}
		return "https://" + ViewerHost + "/viewer.html?file=" + Uri.EscapeDataString(docUrl)
			+ (fileSize > 0L ? "&size=" + fileSize.ToString(System.Globalization.CultureInfo.InvariantCulture) : "")
			+ "&dg=" + (Loc.IsEnglish ? "en" : "fa")
			+ "&bg=" + Uri.EscapeDataString(bg ?? "#1c1c1e")
			+ "&fg=" + Uri.EscapeDataString(fg ?? "#e8e8e8")
			+ "&dark=" + (dark ? "1" : "0")
			+ (picked ? "&pick=1" : "")
			+ "&page=" + Math.Max(1, page)
			+ (wantCover ? "&cover=1" : "")
			+ (zoom > 0.3 ? "&zoom=" + zoom.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "")
			+ "&twrong=" + Uri.EscapeDataString(Loc.T("رمز اشتباهه. دوباره وارد کن"))
			+ "&tpw=" + Uri.EscapeDataString(Loc.T("این PDF رمز داره. رمزش رو وارد کن"))
			+ "&tok=" + Uri.EscapeDataString(Loc.T("تأیید"))
			+ "&terr=" + Uri.EscapeDataString(Loc.T("این PDF باز نشد"))
			+ "&tload=" + Uri.EscapeDataString(Loc.T("در حال باز کردن PDF…"))
			+ "&tsearch=" + Uri.EscapeDataString(Loc.T("جستجو در PDF…"))
			+ "&tnone=" + Uri.EscapeDataString(Loc.T("پیدا نشد"))
			+ "&tdark=" + Uri.EscapeDataString(Loc.T("حالت شب برای صفحه‌ها"));
	}

	public static bool IsAllowedUri(string uri)
	{
		return uri != null && (uri.StartsWith("https://" + ViewerHost + "/", StringComparison.OrdinalIgnoreCase)
			|| uri.StartsWith("https://" + DocHost + "/", StringComparison.OrdinalIgnoreCase)
			|| uri.StartsWith("https://" + ComicHost + "/", StringComparison.OrdinalIgnoreCase));
	}
}
}
