using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace EpubReader.Services
{

// ZIPی که داخلش فایل‌های سند (EPUB، PDF، DOCX، TXT، Markdown) هست، نه عکس کمیک.
// خودش به‌عنوان یک «بسته» وارد کتابخونه می‌شه؛ با کلیک، لیست فایل‌های داخلش نشون داده می‌شه و هر کدوم که انتخاب بشه
// بیرون کشیده می‌شه، به کتابخونه اضافه می‌شه و با نمایشگر خودش باز می‌شه.
public static class ArchiveBundle
{
	public sealed class Entry
	{
		public string FullName;
		public string Name;
		public string Dir;
		public string Ext;
		public long Length;
	}

	private static readonly string[] DocExts = { ".epub", ".pdf", ".docx", ".txt", ".text", ".md", ".markdown", ".mdown" };

	private static readonly Dictionary<string, bool> cache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

	public static bool IsDocExt(string ext)
	{
		return Array.IndexOf(DocExts, (ext ?? "").ToLowerInvariant()) >= 0;
	}

	private static bool Skip(string fullName)
	{
		string n = fullName.Replace('\\', '/');
		if (n.EndsWith("/", StringComparison.Ordinal))
		{
			return true;
		}
		if (n.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) || n.IndexOf("/__MACOSX/", StringComparison.OrdinalIgnoreCase) >= 0)
		{
			return true;
		}
		string file = n.Substring(n.LastIndexOf('/') + 1);
		return file.StartsWith("._", StringComparison.Ordinal) || file.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase) || file.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);
	}

	public static List<Entry> List(string zipPath)
	{
		List<Entry> result = new List<Entry>();
		using (ZipArchive zip = ZipFile.OpenRead(zipPath))
		{
			foreach (ZipArchiveEntry e in zip.Entries)
			{
				string full = e.FullName.Replace('\\', '/');
				if (e.Length <= 0 || Skip(full))
				{
					continue;
				}
				string ext = Path.GetExtension(full).ToLowerInvariant();
				if (!IsDocExt(ext))
				{
					continue;
				}
				int slash = full.LastIndexOf('/');
				result.Add(new Entry
				{
					FullName = full,
					Name = full.Substring(slash + 1),
					Dir = slash > 0 ? full.Substring(0, slash) : "",
					Ext = ext,
					Length = e.Length
				});
			}
		}
		result.Sort((Entry a, Entry b) => NaturalStringComparer.Instance.Compare(a.FullName, b.FullName));
		return result;
	}

	// آیا این ZIP یک «بسته‌ی سند»ه؟ (سند دارد و عکس‌هاش به اندازه‌ی یک کمیک نیست)
	public static bool IsBundle(string path)
	{
		string ext = Path.GetExtension(path ?? "").ToLowerInvariant();
		if ((ext != ".zip" && ext != ".cbz") || !File.Exists(path))
		{
			return false;
		}
		string key = path;
		try
		{
			FileInfo fi = new FileInfo(path);
			key = path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
		}
		catch
		{
		}
		bool known;
		lock (cache)
		{
			if (cache.TryGetValue(key, out known))
			{
				return known;
			}
		}
		bool result = false;
		try
		{
			int docs = 0;
			List<string> names = new List<string>();
			using (ZipArchive zip = ZipFile.OpenRead(path))
			{
				foreach (ZipArchiveEntry e in zip.Entries)
				{
					string full = e.FullName.Replace('\\', '/');
					if (e.Length <= 0 || Skip(full))
					{
						continue;
					}
					names.Add(full);
					if (IsDocExt(Path.GetExtension(full)))
					{
						docs++;
					}
				}
			}
			if (docs > 0)
			{
				int images = CbzParser.SortedImageNames(names).Count;
				result = images == 0 || docs * 4 >= images;
			}
		}
		catch
		{
			result = false;
		}
		lock (cache)
		{
			cache[key] = result;
		}
		return result;
	}

	private static string Md5(string text, int chars)
	{
		using (MD5 md5 = MD5.Create())
		{
			StringBuilder sb = new StringBuilder();
			foreach (byte b in md5.ComputeHash(Encoding.UTF8.GetBytes(text)))
			{
				sb.Append(b.ToString("x2"));
			}
			return sb.ToString().Substring(0, chars);
		}
	}

	private static string Root
	{
		get
		{
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EpubReaderApp", "Archives");
		}
	}

	// فایل داخل ZIP رو (فقط اگه قبلاً بیرون نیومده) توی AppData بیرون می‌کشه و مسیرش رو برمی‌گردونه.
	// اسم فایل همون اسم اصلیه تا عنوان کتاب درست دربیاد؛ پوشه‌ی هر فایل بر اساس مسیرش توی ZIP جداست (تداخل اسم پیش نمیاد)
	public static string Extract(string zipPath, string entryFullName)
	{
		string safe = Path.GetFileName(entryFullName.Replace('/', Path.DirectorySeparatorChar));
		foreach (char c in Path.GetInvalidFileNameChars())
		{
			safe = safe.Replace(c, '_');
		}
		if (safe.Length == 0)
		{
			safe = "file";
		}
		string dir = Path.Combine(Root, Md5(Path.GetFullPath(zipPath).ToLowerInvariant(), 8), Md5(entryFullName, 8));
		Directory.CreateDirectory(dir);
		string target = Path.Combine(dir, safe);
		using (ZipArchive zip = ZipFile.OpenRead(zipPath))
		{
			foreach (ZipArchiveEntry e in zip.Entries)
			{
				if (e.FullName.Replace('\\', '/') != entryFullName)
				{
					continue;
				}
				if (File.Exists(target) && new FileInfo(target).Length == e.Length)
				{
					return target;
				}
				string tmp = target + ".part";
				using (Stream s = e.Open())
				using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
				{
					s.CopyTo(fs);
				}
				if (File.Exists(target))
				{
					File.Delete(target);
				}
				File.Move(tmp, target);
				return target;
			}
		}
		throw new FileNotFoundException(Loc.T("این فایل داخل ZIP پیدا نشد."));
	}
}
}
