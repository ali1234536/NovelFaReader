using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EpubReader.Services
{
    public sealed class OnlineBookItem
    {
        public long Id { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public string Synopsis { get; set; }
        public string Genres { get; set; }
        public string Status { get; set; }
        public string Rating { get; set; }
        public string FileName { get; set; }
        public string FileExt { get; set; }
        public long FileSize { get; set; }
        public string SourceUrl { get; set; }
        public string PostUrl { get; set; }
        public string CoverUrl { get; set; }
        public string DownloadUrl { get; set; }
        public string CreatedAt { get; set; }

        public string FormatBadge
        {
            get { return string.IsNullOrEmpty(FileExt) ? "FILE" : FileExt.ToUpperInvariant(); }
        }

        public string FileSizeText
        {
            get
            {
                if (FileSize <= 0) return "";
                if (FileSize < 1024) return FileSize + " B";
                if (FileSize < 1024 * 1024) return (FileSize / 1024.0).ToString("0.#") + " KB";
                return (FileSize / (1024.0 * 1024.0)).ToString("0.0") + " MB";
            }
        }

        public string MetaLine
        {
            get
            {
                List<string> parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Author)) parts.Add(Author);
                if (!string.IsNullOrWhiteSpace(FormatBadge)) parts.Add(FormatBadge);
                if (!string.IsNullOrWhiteSpace(FileSizeText)) parts.Add(FileSizeText);
                return string.Join("  •  ", parts);
            }
        }
    }

    public sealed class OnlineArchivePage
    {
        public int Total { get; set; }
        public int Page { get; set; }
        public List<OnlineBookItem> Items { get; set; } = new List<OnlineBookItem>();
    }

    public static class OnlineArchiveService
    {
        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpClient client = new HttpClient();
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("EpubReader-OnlineArchive/1.0");
            return client;
        }

        public static string ServerUrl
        {
            get { return (AppSettings.Get("ArchiveServerUrl", "") ?? "").Trim().TrimEnd('/'); }
            set { AppSettings.Set("ArchiveServerUrl", (value ?? "").Trim().TrimEnd('/')); }
        }

        public static string DownloadsFolder
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "EpubReaderApp",
                    "OnlineDownloads");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static async Task<OnlineArchivePage> FetchArchiveAsync(string query, string format, int page, CancellationToken ct)
        {
            string baseUrl = ServerUrl;
            if (string.IsNullOrEmpty(baseUrl))
            {
                throw new InvalidOperationException(Loc.T("آدرس سرور آرشیو هنوز تنظیم نشده است."));
            }

            string url = baseUrl + "/api/archive?page=" + page + "&limit=40";
            if (!string.IsNullOrWhiteSpace(format) && format != "all")
            {
                url += "&format=" + Uri.EscapeDataString(format);
            }
            if (!string.IsNullOrWhiteSpace(query))
            {
                url += "&q=" + Uri.EscapeDataString(query.Trim());
            }

            using (HttpResponseMessage resp = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    throw new Exception(ExtractError(body, "HTTP " + (int)resp.StatusCode));
                }

                JObject root = MiniJson.Parse(body) as JObject;
                if (root == null)
                {
                    throw new Exception(Loc.T("پاسخ سرور نامعتبر است."));
                }

                OnlineArchivePage result = new OnlineArchivePage();
                result.Total = (int)GetLong(root, "total", 0);
                result.Page = (int)GetLong(root, "page", page);

                List<object> rawItems = root.Get("items") as List<object>;
                if (rawItems != null)
                {
                    foreach (object obj in rawItems)
                    {
                        JObject jo = obj as JObject;
                        if (jo == null) continue;
                        result.Items.Add(new OnlineBookItem
                        {
                            Id = GetLong(jo, "id", 0),
                            Title = GetStr(jo, "title"),
                            Author = GetStr(jo, "author"),
                            Synopsis = GetStr(jo, "synopsis"),
                            Genres = GetStr(jo, "genres"),
                            Status = GetStr(jo, "status"),
                            Rating = GetStr(jo, "rating"),
                            FileName = GetStr(jo, "fileName"),
                            FileExt = GetStr(jo, "fileExt"),
                            FileSize = GetLong(jo, "fileSize", 0),
                            SourceUrl = GetStr(jo, "sourceUrl"),
                            PostUrl = GetStr(jo, "postUrl"),
                            CoverUrl = GetStr(jo, "coverUrl"),
                            DownloadUrl = GetStr(jo, "downloadUrl"),
                            CreatedAt = GetStr(jo, "createdAt")
                        });
                    }
                }
                return result;
            }
        }

        public static async Task<byte[]> FetchBytesAsync(string url, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            using (HttpResponseMessage resp = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public static async Task<string> DownloadBookAsync(OnlineBookItem item, IProgress<double> progress, CancellationToken ct)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.DownloadUrl))
            {
                throw new InvalidOperationException(Loc.T("لینک دانلود معتبر نیست."));
            }

            string safeName = SanitizeFileName(item.FileName);
            if (string.IsNullOrWhiteSpace(Path.GetExtension(safeName)) && !string.IsNullOrWhiteSpace(item.FileExt))
            {
                safeName += "." + item.FileExt;
            }
            string destPath = Path.Combine(DownloadsFolder, safeName);
            string tempPath = destPath + ".part";

            using (HttpResponseMessage resp = await http.GetAsync(item.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                {
                    string errBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    throw new Exception(ExtractError(errBody, "HTTP " + (int)resp.StatusCode));
                }

                long? totalBytes = resp.Content.Headers.ContentLength;
                if ((!totalBytes.HasValue || totalBytes.Value <= 0) && item.FileSize > 0)
                {
                    totalBytes = item.FileSize;
                }

                using (Stream contentStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    long totalRead = 0;
                    int read;
                    while ((read = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                        totalRead += read;
                        if (progress != null && totalBytes.HasValue && totalBytes.Value > 0)
                        {
                            double pct = Math.Min(100.0, totalRead * 100.0 / totalBytes.Value);
                            progress.Report(pct);
                        }
                    }
                }
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tempPath, destPath);
            if (progress != null) progress.Report(100.0);
            return destPath;
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "book.epub";
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name.Trim();
        }

        private static string ExtractError(string body, string fallback)
        {
            try
            {
                JObject jo = MiniJson.Parse(body) as JObject;
                if (jo != null)
                {
                    string err = GetStr(jo, "error");
                    if (!string.IsNullOrWhiteSpace(err)) return err;
                }
            }
            catch { }
            return fallback;
        }

        private static string GetStr(JObject jo, string key)
        {
            object v = jo.Get(key);
            return v == null ? "" : v.ToString();
        }

        private static long GetLong(JObject jo, string key, long def)
        {
            object v = jo.Get(key);
            if (v is long) return (long)v;
            if (v is int) return (int)v;
            long parsed;
            if (v != null && long.TryParse(v.ToString(), out parsed)) return parsed;
            return def;
        }
    }
}
