using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using EpubReader.Models;
using EpubReader.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace EpubReader
{

    public partial class MainWindow : Window
    {
        private EpubBook currentBook;

        private Book currentLibraryBook;

        private bool continuousMode = false;

        private bool isProgrammaticSelection = false;

        private bool isAppendingChapter = false;

        // شماره‌ی نسخه‌ی صفحه‌ی فعلی + اولین و آخرین بخشی که توی صفحه بارگذاری شده (برای حالت پیوسته)
        private int docGen = 0;

        private int contFirst = 0;

        private int contLast = 0;

        private DispatcherTimer scrollCheckTimer;

        // یادآوری حمایت: هر ۳۰ دقیقه خواندن (ثانیه‌ها بین دفعه‌ها ذخیره می‌شود)
        private const int SupportIntervalSeconds = 30 * 60;

        private DispatcherTimer supportTimer;

        private int supportSeconds = 0;

        // true یعنی متن بخشِ در حال خواندن لاتین/چپ‌به‌راست است (برای جهت ویجت حمایت)
        private bool readerTextIsLtr = false;

        private int supportSaveTick = 0;

        private int currentFontSize = 18;

        private string currentFontFamily = "Tahoma";

        private string currentTheme = "dark";

        private System.Windows.Media.Effects.Effect savedReaderEffect;

        private class ReaderTheme
        {
            public string Key;
            private Func<string> nameFn;
            public string Bg;
            public string Text;
            public string ScrollThumb;
            public string ScrollTrack;
            public string Divider;
            public bool IsDark;

            // اسم تم به زبان انتخاب‌شده
            public string Name { get { return nameFn(); } }

            public ReaderTheme(string key, string name, string bg, string text, string thumb, string track, string divider, bool isDark)
                : this(key, () => Loc.T(name), bg, text, thumb, track, divider, isDark)
            {
            }

            public ReaderTheme(string key, Func<string> nameFn, string bg, string text, string thumb, string track, string divider, bool isDark)
            {
                Key = key;
                this.nameFn = nameFn;
                Bg = bg;
                Text = text;
                ScrollThumb = thumb;
                ScrollTrack = track;
                Divider = divider;
                IsDark = isDark;
            }
        }

        // ---- رنگ‌های پس‌زمینه خوانش: از اینجا می‌تونی رنگ اضافه/کم کنی ----
        private static readonly ReaderTheme[] Themes = new ReaderTheme[]
        {
        new ReaderTheme("dark",  "تیره",     "#1C1A2A", "#E4E1F0", "#A78BFA", "#1C1A29", "#2A2838", true),
        new ReaderTheme("white", "سفید",     "#FFFFFF", "#000000", "#C0C0C0", "#F0F0F0", "#EEEEEE", false),
        new ReaderTheme("cream", "کرمی",     "#F4ECD8", "#3B2F1E", "#C9B48A", "#EADFC4", "#D9CCAA", false),
        new ReaderTheme("black", "مشکی",     "#000000", "#C8C8C8", "#555555", "#111111", "#222222", true),
        new ReaderTheme("gray",  "خاکستری",  "#2F3237", "#E0E0E0", "#7A7F87", "#26282C", "#41454B", true),
        new ReaderTheme("green", "سبز ملایم", "#DCE8D5", "#1F2D1F", "#9DB594", "#CFDDC7", "#BCCFB2", false)
        };

        // تم صفحه‌ی خواندن برای هر شخصیت (شب و روز) از روی پالت خودش ساخته می‌شه
        private static readonly ReaderTheme[] CharacterPages = BuildCharacterPages();

        private static ReaderTheme[] BuildCharacterPages()
        {
            List<ReaderTheme> list = new List<ReaderTheme>();
            foreach (CharacterTheme c in CharacterThemes.All)
            {
                list.Add(new ReaderTheme(c.PageKeyNight, () => Loc.F("{0} (شب)", c.Name), c.Dark.Card, c.Dark.Text, c.Dark.Accent, c.Dark.Sidebar, c.Dark.Border, true));
                list.Add(new ReaderTheme(c.PageKeyDay, () => Loc.F("{0} (روز)", c.Name), c.Light.Hero1, c.Light.Text, c.Light.Accent, c.Light.Hover, c.Light.Border, false));
            }
            return list.ToArray();
        }

        private static ReaderTheme FindTheme(string key)
        {
            foreach (ReaderTheme t in Themes)
            {
                if (t.Key == key)
                {
                    return t;
                }
            }
            foreach (ReaderTheme t in CharacterPages)
            {
                if (t.Key == key)
                {
                    return t;
                }
            }
            return null;
        }

        private ReaderTheme GetCurrentTheme()
        {
            ReaderTheme found = FindTheme(currentTheme);
            return found != null ? found : Themes[0];
        }

        // وقتی تم شخصیت فعاله، صفحه‌ی «تیره/سفید» به شب/روزِ همون شخصیت تبدیل می‌شه؛ بقیه‌ی رنگ‌ها دست نمی‌خورن
        private ReaderTheme GetThemeForBook(Book book)
        {
            string key = book.Theme;
            CharacterTheme ch = ThemeManager.ActiveCharacter;
            if (string.IsNullOrEmpty(key))
            {
                key = ThemeManager.IsLight ? "white" : "dark";
            }
            if (ch != null)
            {
                if (key == "dark" || (key.StartsWith("rz.") && key.EndsWith(".night")))
                {
                    key = ch.PageKeyNight;
                }
                else if (key == "white" || (key.StartsWith("rz.") && key.EndsWith(".day")))
                {
                    key = ch.PageKeyDay;
                }
            }
            else if (key.StartsWith("rz."))
            {
                key = key.EndsWith(".night") ? "dark" : "white";
            }
            ReaderTheme found = FindTheme(key);
            return found != null ? found : Themes[0];
        }

        private static Brush HexBrush(string hex)
        {
            return (Brush)new BrushConverter().ConvertFromString(hex);
        }

        private void BuildThemeButtons()
        {
            ThemePanel.Children.Clear();
            List<ReaderTheme> dots = new List<ReaderTheme>();
            CharacterTheme activeChar = ThemeManager.ActiveCharacter;
            if (activeChar != null)
            {
                dots.Add(FindTheme(activeChar.PageKeyNight));
                dots.Add(FindTheme(activeChar.PageKeyDay));
            }
            foreach (ReaderTheme bt in Themes)
            {
                if (activeChar != null && (bt.Key == "dark" || bt.Key == "white"))
                {
                    continue;
                }
                dots.Add(bt);
            }
            foreach (ReaderTheme t in dots)
            {
                System.Windows.Shapes.Ellipse dot = new System.Windows.Shapes.Ellipse();
                dot.Width = 22.0;
                dot.Height = 22.0;
                dot.Margin = new Thickness(3.0, 0.0, 3.0, 0.0);
                dot.Fill = HexBrush(t.Bg);
                dot.Stroke = HexBrush("#4C4766");
                dot.StrokeThickness = 1.5;
                dot.Tag = t.Key;
                dot.ToolTip = t.Name;
                dot.Cursor = Cursors.Hand;
                dot.MouseLeftButtonUp += ThemeDot_MouseLeftButtonUp;
                ThemePanel.Children.Add(dot);
            }
        }

        private void ThemeDot_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement el = sender as FrameworkElement;
            string key = (el != null) ? (el.Tag as string) : null;
            if (key == null || key == currentTheme)
            {
                return;
            }
            currentTheme = key;
            if (pdfSource != null && currentLibraryBook != null)
            {
                // کاربر خودش رنگ انتخاب کرده: برای همین فایل ذخیره می‌شه تا دفعه‌ی بعد دوباره همون رنگ بیاد
                AppSettings.Set("PdfLook." + currentLibraryBook.Id, "1");
            }
            UpdateDarkModeButton();
            ReloadCurrentChapterWithNewStyle();
            SaveBookSettings();
        }

        // کلیدهای میانبر شخصی وقتی فوکوس داخل مرورگر کتاب باشه از اینجا میاد
        public bool HandleBrowserCombo(int keyCode, bool ctrl, bool shift, bool alt)
        {
            ModifierKeys mods = ModifierKeys.None;
            if (ctrl) mods |= ModifierKeys.Control;
            if (shift) mods |= ModifierKeys.Shift;
            if (alt) mods |= ModifierKeys.Alt;
            string combo = ShortcutService.FromKey(KeyInterop.KeyFromVirtualKey(keyCode), mods);
            string id = ShortcutService.ResolveCombo(combo, "rd.");
            if (id == null)
            {
                return false;
            }
            Dispatcher.BeginInvoke(new Action(() => RunReaderAction(id)));
            return true;
        }

        private void RunReaderAction(string id)
        {
            RoutedEventArgs args = new RoutedEventArgs();
            switch (id)
            {
                case "rd.next":
                    btnNextChapter_Click(btnNextChapter, args);
                    break;
                case "rd.prev":
                    btnPrevChapter_Click(btnPrevChapter, args);
                    break;
                case "rd.fontUp":
                    btnFontIncrease_Click(btnFontIncrease, args);
                    break;
                case "rd.fontDown":
                    btnFontDecrease_Click(btnFontDecrease, args);
                    break;
                case "rd.addFont":
                    btnAddFont_Click(btnAddFont, args);
                    break;
                case "rd.spacing":
                    popupSpacing.IsOpen = !popupSpacing.IsOpen;
                    break;
                case "rd.fullscreen":
                    ToggleFullScreen();
                    break;
                case "rd.continuous":
                    btnContinuousMode_Click(btnContinuousMode, args);
                    break;
                case "rd.scrollUp":
                    ScrollReaderPage(-1);
                    break;
                case "rd.scrollDown":
                    ScrollReaderPage(1);
                    break;
                case "rd.openFile":
                    btnOpen_Click(btnOpen, args);
                    break;
                case "rd.maximize":
                    if (!isFullScreen)
                    {
                        WindowMax.Toggle(this);
                    }
                    break;
                case "rd.minimize":
                    btnMinimize_Click(btnMinimize, args);
                    break;
                case "rd.close":
                    btnClose_Click(btnClose, args);
                    break;
            }
        }

        private void ScrollReaderPage(int direction)
        {
            try
            {
                string js = "(function(){var d=document.documentElement,b=document.body;var h=d.clientHeight||b.clientHeight||0;var v=Math.max(d.scrollTop||0,b.scrollTop||0)+(" + direction + ")*Math.round(h*0.8);if(v<0)v=0;d.scrollTop=v;b.scrollTop=v;})();";
                RunScriptAsync(js);
            }
            catch
            {
            }
        }

        // کلید F11 / Esc وقتی فوکوس داخل خود مرورگر کتاب باشه از اینجا میاد
        public void HandleBrowserKey(int keyCode)
        {
            if (keyCode == 122)
            {
                ToggleFullScreen();
            }
            else if (keyCode == 27 && isFullScreen)
            {
                ToggleFullScreen();
            }
        }

        private DispatcherTimer fontNoticeTimer;

        private const int MinFontSize = 10;

        private const int MaxFontSize = 72;

        private bool isLoadingBookSettings = false;

        private bool isFullScreen = false;

        private WindowState previousWindowState = WindowState.Normal;

        public MainWindow()
        {
            InitializeComponent();
            Loc.Prepare(this);
            ApplyFootnoteButton();
            WindowMax.Attach(this, () => isFullScreen);
            StateChanged += (object s, EventArgs e) => ApplySpacingLive();
            PopulateFontList();
            LoadSpacingSettings();

            InitWebViewHooks();
            BuildThemeButtons();
            UpdateDarkModeButton();
            StartSupportReminder();
            MouseFx.Changed += OnMouseFxChanged;
            Closing += (object s, System.ComponentModel.CancelEventArgs e) =>
            {
                try
                {
                    if (!IsVisible)
                    {
                        // پنجره‌ی هنوز-نمایش-داده‌نشده داره بسته می‌شه؛ برای پیدا کردن علتش توی لاگ می‌نویسیم
                        LibraryService.LogOpen("[Reader] closing while hidden:\n" + Environment.StackTrace);
                    }
                }
                catch
                {
                }
            };
            Closed += (object s, EventArgs e) =>
            {
                windowClosed = true;
                MouseFx.Changed -= OnMouseFxChanged;
                StopScrollWatcher();
                StopSupportReminder();
                if (posSaveTimer != null) { posSaveTimer.Stop(); }
                if (pdfSaveTimer != null) { pdfSaveTimer.Stop(); }
                if (fontNoticeTimer != null) { fontNoticeTimer.Stop(); }
                if (barsNoZTimer != null) { barsNoZTimer.Stop(); }
                CreditXp(xpTracker.Flush());
                FlushPdfProgress();
                ShutdownWebView();
                CleanupCurrentBook();
            };
        }

        private bool windowClosed;

        // اگه این پنجره بسته شده باشه دیگه نباید برای باز کردن کتاب استفاده بشه
        public bool IsClosedWindow
        {
            get { return windowClosed; }
        }

        // نشانگر تم موقع عوض شدن تم یا حالت موس توی صفحه‌ی خواندن هم به‌روز می‌شه
        private async void OnMouseFxChanged(object sender, EventArgs e)
        {
            if (windowClosed)
            {
                return;
            }
            try
            {
                string css = (MouseFx.ReaderFxCss ?? "").Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "").Replace("\n", "\\n");
                await RunScriptAsync("(function(){var s=document.getElementById('rdrCursor');if(!s){s=document.createElement('style');s.id='rdrCursor';document.head.appendChild(s);}s.textContent='" + css + "';})()");
            }
            catch
            {
            }
        }

        private void StartSupportReminder()
        {
            int saved;
            if (!int.TryParse(AppSettings.Get("supportSeconds", "0"), out saved) || saved < 0)
            {
                saved = 0;
            }
            supportSeconds = saved;
            supportTimer = new DispatcherTimer();
            supportTimer.Interval = TimeSpan.FromSeconds(10);
            supportTimer.Tick += SupportTimer_Tick;
            supportTimer.Start();
        }

        private void StopSupportReminder()
        {
            if (supportTimer != null)
            {
                supportTimer.Stop();
                supportTimer = null;
            }
            SaveSupportSeconds();
        }

        private void SaveSupportSeconds()
        {
            AppSettings.Set("supportSeconds", supportSeconds.ToString());
            AppSettings.Save();
        }

        // فقط وقتی کتاب باز است، پنجره فعال است و کوچک نشده، زمان خواندن حساب می‌شود
        private void SupportTimer_Tick(object sender, EventArgs e)
        {
            if (currentBook == null || !IsActive || WindowState == WindowState.Minimized || SupportToast.Current != null)
            {
                return;
            }
            supportSeconds += 10;
            if (supportSeconds >= SupportIntervalSeconds)
            {
                supportSeconds = 0;
                SaveSupportSeconds();
                supportSaveTick = 0;
                SupportToast.ShowFor(this, ReaderCard, readerTextIsLtr);
                return;
            }
            supportSaveTick++;
            if (supportSaveTick >= 6)
            {
                supportSaveTick = 0;
                SaveSupportSeconds();
            }
        }

        private void CleanupCurrentBook()
        {
            AppSettings.Save();
            PdfViewerHost.CloseComic();
            if (currentBook != null && !string.IsNullOrEmpty(currentBook.ExtractPath))
            {
                // پاک کردن پوشه‌ی موقت (مخصوصاً کمیک‌ها که هزاران عکس دارن) نباید برنامه رو هنگ کنه: توی پس‌زمینه و با چند بار تلاش
                string toDelete = currentBook.ExtractPath;
                Task.Run(() =>
                {
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            if (!Directory.Exists(toDelete))
                            {
                                return;
                            }
                            Directory.Delete(toDelete, recursive: true);
                            return;
                        }
                        catch
                        {
                            System.Threading.Thread.Sleep(600);
                        }
                    }
                });
            }
        }

        public bool OpenBook(Book book, EpubBook preloaded = null)
        {
            if (windowClosed)
            {
                return false;
            }
            try
            {
                CleanupCurrentBook();
                currentLibraryBook = book;
                string bookExt = Path.GetExtension(book.FilePath ?? "").ToLowerInvariant();
                pdfSource = null;
                comicMode = false;
                comicNative = false;
                docKind = null;
                if (bookExt == ".pdf")
                {
                    pdfSource = book.FilePath;
                }
                else if (bookExt == ".cbz" || bookExt == ".zip")
                {
                    pdfSource = book.FilePath;
                    comicMode = true;
                    comicNative = true;
                }
                else if (NativeBooks.DocKindOf(book.FilePath) != null)
                {
                    pdfSource = book.FilePath;
                    docKind = NativeBooks.DocKindOf(book.FilePath);
                }
                else
                {
                    pdfSource = BookConverter.PdfSourceFor(book.FilePath);
                    if (pdfSource == null && BookConverter.IsComicBook(book.FilePath))
                    {
                        pdfSource = book.FilePath;
                        comicMode = true;
                    }
                }
                if (pdfSource == null && docKind == null)
                {
                    string dk = BookConverter.DocKindFor(book.FilePath);
                    if (dk != null)
                    {
                        pdfSource = book.FilePath;
                        docKind = dk;
                    }
                }
                ApplyPdfChrome(pdfSource != null);
                ApplyAutoHideButton();
                if (barsHidden && (pdfSource != null || !autoHideBars))
                {
                    SetBarsHidden(false);
                }
                xpKey = null;
                ResolveXpKeyAsync(book);
                pdfTotalPages = 0;
                pdfPendingPage = 0;
                pdfShown = false;
                pdfOutlinePages = null;
                currentBook = preloaded ?? NativeBooks.Open(book.FilePath);
                LibraryService.LogOpen("[Reader] loaded: " + book.FilePath + " | extract=" + currentBook.ExtractPath + " | chapters=" + currentBook.Chapters.Count + " | startIndex=" + book.LastChapterIndex);
                if (!string.IsNullOrEmpty(currentBook.CoverImagePath))
                {
                    currentLibraryBook.CoverImagePath = currentBook.CoverImagePath;
                }
                string shownTitle = string.IsNullOrEmpty(book.DisplayTitle) ? currentBook.Title : book.DisplayTitle;
                txtBookTitle.Text = shownTitle;
                ApplyTitleDirection(txtBookTitle, shownTitle ?? "");
                listBoxChapters.Items.Clear();
                foreach (ChapterItem chapter in currentBook.Chapters)
                {
                    ListBoxItem chapterEntry = new ListBoxItem();
                    chapterEntry.Content = chapter.Title;
                    chapterEntry.FlowDirection = IsLatinText(chapter.Title ?? "") ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
                    listBoxChapters.Items.Add(chapterEntry);
                }
                LoadBookSettings(book);
                int startIndex = book.LastChapterIndex;
                if (startIndex < 0 || startIndex >= listBoxChapters.Items.Count)
                {
                    startIndex = 0;
                }
                if (listBoxChapters.Items.Count > 0)
                {
                    if (pdfSource == null)
                    {
                        PrepareRestoreFor(book, startIndex);
                    }
                    listBoxChapters.SelectedIndex = startIndex;
                }
                return true;
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در باز کردن کتاب:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
                return false;
            }
        }

        private void LoadBookSettings(Book book)
        {
            isLoadingBookSettings = true;
            currentFontSize = ((book.FontSize > 0) ? book.FontSize : 18);
            currentFontFamily = (string.IsNullOrEmpty(book.FontFamily) ? "Tahoma" : book.FontFamily);
            currentTheme = GetThemeForBook(book).Key;
            BuildThemeButtons();
            txtFontSize.Text = currentFontSize.ToString();
            UpdateDarkModeButton();
            RefreshFontList();
            LoadSpacingForBook(book);
            isLoadingBookSettings = false;
        }

        private void SaveBookSettings()
        {
            if (currentLibraryBook != null)
            {
                currentLibraryBook.FontFamily = currentFontFamily;
                currentLibraryBook.FontSize = currentFontSize;
                currentLibraryBook.Theme = currentTheme;
                currentLibraryBook.IsDarkMode = GetCurrentTheme().IsDark;
                LibraryService.AddOrUpdateBook(currentLibraryBook);
            }
        }


        private Book GetOrCreateLibraryBookFast(string filePath, EpubBook epub)
        {
            System.Collections.Generic.List<Book> all = LibraryService.LoadBooks();
            Book existing = all.Find((Book b) => string.Equals(b.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                return existing;
            }
            Book book = new Book();
            book.Id = Guid.NewGuid().ToString("N");
            book.Title = epub.Title;
            book.FilePath = filePath;
            book.CoverImagePath = epub.CoverImagePath;
            book.TotalChapters = epub.Chapters.Count;
            book.LastChapterIndex = 0;
            book.DateAdded = DateTime.Now.ToString("yyyy-MM-dd");
            LibraryService.AddOrUpdateBook(book);

            all = LibraryService.LoadBooks();
            Book saved = all.Find((Book b) => string.Equals(b.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (saved == null)
            {
                throw new InvalidOperationException(Loc.T("افزودن کتاب به کتابخونه انجام نشد."));
            }
            return saved;
        }

        private async void btnOpen_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.Filter = Loc.T("کتاب‌ها (EPUB، PDF، TXT، Markdown، DOCX، CBZ، ZIP)") + "|" + BookConverter.DialogPatterns;
            openFileDialog.Title = Loc.T("انتخاب فایل کتاب");
            OpenFileDialog ofd = openFileDialog;
            if (ofd.ShowDialog() != true)
            {
                return;
            }
            try
            {
                string pickedFile = ofd.FileName;
                string openPath = pickedFile;
                if (ArchiveBundle.IsBundle(pickedFile))
                {
                    // ZIPِ سند: فایل مورد نظر رو از لیست داخلش انتخاب کن
                    ArchiveBundle.Entry pick = ArchiveWindow.Pick(this, Path.GetFileName(pickedFile), ArchiveBundle.List(pickedFile));
                    if (pick == null)
                    {
                        return;
                    }
                    openPath = await Task.Run(() => ArchiveBundle.Extract(pickedFile, pick.FullName));
                }
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    string targetPath = openPath;
                    EpubBook preloaded = await Task.Run(() => NativeBooks.Open(targetPath));
                    Book libraryBook = await Task.Run(() => GetOrCreateLibraryBookFast(targetPath, preloaded));
                    LibraryService.MarkAsOpened(libraryBook.FilePath);
                    libraryBook.LastOpenedDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    OpenBook(libraryBook, preloaded);
                }
                finally
                {
                    Mouse.OverrideCursor = null;
                }
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در باز کردن فایل:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (isFullScreen)
            {
                return;
            }
            if (e.ClickCount == 2)
            {
                WindowMax.Toggle(this);
                return;
            }
            if (WindowState == WindowState.Maximized)
            {
                return;
            }
            DragMove();
        }

        private void btnMaximize_Click(object sender, RoutedEventArgs e)
        {
            if (!isFullScreen)
            {
                WindowMax.Toggle(this);
            }
        }

        private void btnMinimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private async void PdfStep(int dir)
        {
            try { await webBrowser1.CoreWebView2.ExecuteScriptAsync("window.__pdfStep&&window.__pdfStep(" + dir + ")"); }
            catch { }
        }

        // در حالت PDF کنترل‌های مخصوص متن (فونت/فاصله/حالت پیوسته) پنهان می‌شوند
        private void ApplyPdfChrome(bool pdf)
        {
            var vis = pdf ? Visibility.Collapsed : Visibility.Visible;
            icoFontTop.Visibility = vis;
            boxFontSearch.Visibility = vis;
            cmbFontFamily.Visibility = vis;
            btnAddFont.Visibility = vis;
            btnSpacing.Visibility = vis;
            txtFontSize.Visibility = vis;
            btnContinuousMode.Visibility = vis;
            btnFootnote.Visibility = vis;
            btnMarks.Visibility = vis;
            btnAutoHide.Visibility = vis;
            txtCurrentLabel.Text = Loc.T(pdf ? "صفحه فعلی" : "بخش فعلی");
            txtPrevLabel.Text = Loc.T(pdf ? "صفحه قبلی" : "بخش قبلی");
            txtNextLabel.Text = Loc.T(pdf ? "صفحه بعدی" : "بخش بعدی");
            txtOpenLabel.Text = Loc.T(pdf ? "باز کردن فایل" : "باز کردن فایل کتاب");
            txtChapterListHeader.Text = Loc.T("فهرست بخش‌ها");
            // صفحه‌ها در خود نمایشگر PDF (سمت چپ) هستند؛ فهرست بخش فقط وقتی فهرست مطالب داشته باشد دیده می‌شود
            txtChapterListHeader.Visibility = vis == Visibility.Collapsed ? Visibility.Collapsed : Visibility.Visible;
            listBoxChapters.Visibility = txtChapterListHeader.Visibility;
            if (pdf)
            {
                txtChapterPosition.Text = "";
            }
        }

        private void btnNextChapter_Click(object sender, RoutedEventArgs e)
        {
            if (pdfSource != null)
            {
                PdfStep(1);
                return;
            }
            if (currentBook != null && listBoxChapters.SelectedIndex < listBoxChapters.Items.Count - 1)
            {
                listBoxChapters.SelectedIndex++;
            }
        }

        private void btnPrevChapter_Click(object sender, RoutedEventArgs e)
        {
            if (pdfSource != null)
            {
                PdfStep(-1);
                return;
            }
            if (currentBook != null && listBoxChapters.SelectedIndex > 0)
            {
                listBoxChapters.SelectedIndex--;
            }
        }

        private void listBoxChapters_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (pdfSource != null && pdfOutlinePages != null)
            {
                // PDF: انتخاب از فهرست بخش‌ها (outline خود PDF) = پرش به صفحه‌ی اون
                if (!isProgrammaticSelection && listBoxChapters.SelectedIndex >= 0 && listBoxChapters.SelectedIndex < pdfOutlinePages.Count)
                {
                    RunScriptAsync("window.__pdfGoto&&window.__pdfGoto(" + pdfOutlinePages[listBoxChapters.SelectedIndex] + ");");
                }
                return;
            }
            if (currentBook != null && listBoxChapters.SelectedIndex >= 0 && !isProgrammaticSelection)
            {
                ChapterItem chapter = currentBook.Chapters[listBoxChapters.SelectedIndex];
                txtChapterTitle.Text = chapter.Title;
                txtChapterTitle.FlowDirection = Loc.Flow;
                Loc.FixTextDirection(txtChapterTitle);
                ApplyTitleDirection(txtChapterTitle, chapter.Title ?? "");
                LoadChapterContent(chapter.FilePath);
                txtChapterPosition.Text = Loc.F("{0} از {1}", listBoxChapters.SelectedIndex + 1, listBoxChapters.Items.Count);
                SaveReadingProgress(listBoxChapters.SelectedIndex);
            }
        }

        // ---- ذخیره‌ی دقیق جای خواندن (داخل بخش) برای EPUB ----
        private DispatcherTimer posSaveTimer;

        private int pendingRestoreIdx = -1;

        private double pendingRestoreFrac = 0.0;

        private string PosKey()
        {
            return (currentLibraryBook != null) ? "ReadPos." + currentLibraryBook.Id : null;
        }

        private void SchedulePosSave()
        {
            if (pdfSource != null || currentBook == null || currentLibraryBook == null || pendingRestoreIdx >= 0)
            {
                return;
            }
            if (posSaveTimer == null)
            {
                posSaveTimer = new DispatcherTimer();
                posSaveTimer.Interval = TimeSpan.FromMilliseconds(1500);
                posSaveTimer.Tick += async (object s, EventArgs e) =>
                {
                    posSaveTimer.Stop();
                    await SavePosNow();
                };
            }
            posSaveTimer.Stop();
            posSaveTimer.Start();
        }

        private async Task SavePosNow()
        {
            try
            {
                string key = PosKey();
                if (key == null || pdfSource != null || pendingRestoreIdx >= 0)
                {
                    return;
                }
                string text = JsonToString(await RunScriptAsync("window.__rdrPos?window.__rdrPos():''"));
                if (!string.IsNullOrEmpty(text) && text.Contains("|"))
                {
                    AppSettings.Set(key, text);
                }
            }
            catch
            {
            }
        }

        private void PrepareRestoreFor(Book book, int startIndex)
        {
            pendingRestoreIdx = -1;
            try
            {
                string v = AppSettings.Get("ReadPos." + book.Id, "");
                string[] parts = v.Split('|');
                int idx;
                double frac;
                if (parts.Length == 2 && int.TryParse(parts[0], out idx) && idx == startIndex
                    && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out frac) && frac > 0.001)
                {
                    pendingRestoreIdx = idx;
                    pendingRestoreFrac = frac;
                }
            }
            catch
            {
            }
        }

        private async void RunPendingRestore()
        {
            int idx = pendingRestoreIdx;
            double frac = pendingRestoreFrac;
            await Task.Delay(150);
            await RunScriptAsync("window.__rdrRestore&&window.__rdrRestore(" + idx + "," + frac.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) + ");");
            await Task.Delay(400);
            pendingRestoreIdx = -1;
        }

        // جای دقیق خواندن داخل صفحه (برای PDF و کمیک): اگه صفحه‌ی ذخیره‌شده همون صفحه‌ی شروع باشه، فاصله‌ی داخل صفحه هم داده می‌شه
        private string PdfOffParam(int startPage)
        {
            try
            {
                if (currentLibraryBook == null)
                {
                    return "";
                }
                string[] parts = AppSettings.Get("ReadPos." + currentLibraryBook.Id, "").Split('|');
                int pg;
                double frac;
                if (parts.Length == 2 && int.TryParse(parts[0], out pg) && pg == startPage
                    && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out frac) && frac > 0.001 && frac < 1.0)
                {
                    return "&off=" + frac.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch
            {
            }
            return "";
        }

        // آیا کاربر برای این PDF رنگ/حالت صفحه انتخاب کرده؟ (پیش‌فرض: رنگ اصلی فایل، بدون فیلتر)
        private bool IsPdfLookPicked()
        {
            return currentLibraryBook != null && AppSettings.Get("PdfLook." + currentLibraryBook.Id, "0") == "1";
        }

        private void SaveReadingProgress(int chapterIndex)
        {
            if (pdfSource != null)
            {
                // پیشرفت PDF با شماره‌ی صفحه از خود نمایشگر PDF می‌رسه
                return;
            }
            if (currentLibraryBook != null)
            {
                currentLibraryBook.LastChapterIndex = chapterIndex;
                LibraryService.AddOrUpdateBook(currentLibraryBook);
                int leftUnit = xpTracker.Enter(chapterIndex);
                CreditXp(leftUnit);
            }
        }

        // XP بخش‌ها: فقط بخشی که دیده شده، حداقل ۵ ثانیه توش مونده و ازش رفتی، یک‌بار XP می‌ده (کتاب خصوصی XP نمی‌ده)
        private readonly XpSessionTracker xpTracker = new XpSessionTracker();

        // کلید XP کتاب: هش محتوای فایل (تا حذف و افزودن دوباره‌ی کتاب XP تازه نده). تا حاضر شدن هش، Id خود کتاب استفاده می‌شه و بعدش ورودی‌ش منتقل می‌شه
        private string xpKey;

        private async void ResolveXpKeyAsync(Book book)
        {
            if (book == null || string.IsNullOrEmpty(book.FilePath))
            {
                return;
            }
            string path = book.FilePath;
            string id = book.Id;
            try
            {
                string hash = await Task.Run(() => ReadingRecordStore.Sha256OfFile(path));
                if (currentLibraryBook == null || currentLibraryBook.Id != id)
                {
                    return;
                }
                string key = XpLedger.ContentKeyFor(hash);
                XpStore.TransferLedger(id, key);
                xpKey = key;
            }
            catch
            {
                // هش نشد: کتاب با Id کار می‌کنه
            }
        }

        private int pdfTotalPages;

        // جلد کتاب PDF = صفحه‌ی اولش (از خود نمایشگر می‌رسه)
        private void SavePdfCover(string base64)
        {
            if (pdfSource == null || currentLibraryBook == null || string.IsNullOrEmpty(base64) || base64.Length > 4000000)
            {
                return;
            }
            try
            {
                byte[] jpg = Convert.FromBase64String(base64);
                if (jpg.Length < 200)
                {
                    return;
                }
                string covers = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EpubReaderApp", "Covers");
                Directory.CreateDirectory(covers);
                string key;
                using (System.Security.Cryptography.MD5 md5 = System.Security.Cryptography.MD5.Create())
                {
                    key = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes((currentLibraryBook.FilePath ?? "").ToLowerInvariant()))).Replace("-", "").ToLowerInvariant();
                }
                string dest = Path.Combine(covers, "cover_" + key + ".jpg");
                File.WriteAllBytes(dest, jpg);
                currentLibraryBook.CoverImagePath = dest;
                LibraryService.AddOrUpdateBook(currentLibraryBook);
            }
            catch
            {
                // جلد نشد: کتاب بدون جلد می‌مونه
            }
        }

        // صفحه‌ی هر ردیفِ فهرست بخش‌ها وقتی PDF بازه (از outline خود PDF)
        private List<int> pdfOutlinePages;

        // outline خود PDF می‌شه فهرست بخش‌های برنامه؛ ردیف‌های تو در تو کمی تو رفتگی دارن
        private void OnPdfOutline(string encoded)
        {
            if (pdfSource == null)
            {
                return;
            }
            try
            {
                List<object> items = MiniJson.Parse(Uri.UnescapeDataString(encoded ?? "")) as List<object>;
                if (items == null || items.Count == 0)
                {
                    return;
                }
                txtChapterListHeader.Text = Loc.T("فهرست مطالب");
                txtChapterListHeader.Visibility = Visibility.Visible;
                listBoxChapters.Visibility = Visibility.Visible;
                List<int> pages = new List<int>();
                List<ListBoxItem> entries = new List<ListBoxItem>();
                foreach (object o in items)
                {
                    JObject j = o as JObject;
                    if (j == null || !(j.Get("p") is long))
                    {
                        continue;
                    }
                    string title = j.Get("t") as string;
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        continue;
                    }
                    int depth = j.Get("d") is long ? (int)Math.Min(2L, (long)j.Get("d")) : 0;
                    ListBoxItem entry = new ListBoxItem();
                    entry.Content = title;
                    entry.FlowDirection = IsLatinText(title) ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
                    entry.Padding = new Thickness(8 + depth * 14, entry.Padding.Top, 8, entry.Padding.Bottom);
                    entries.Add(entry);
                    pages.Add((int)Math.Max(1L, (long)j.Get("p")));
                }
                if (entries.Count == 0)
                {
                    return;
                }
                isProgrammaticSelection = true;
                try
                {
                    listBoxChapters.Items.Clear();
                    foreach (ListBoxItem it in entries)
                    {
                        listBoxChapters.Items.Add(it);
                    }
                    pdfOutlinePages = pages;
                }
                finally
                {
                    isProgrammaticSelection = false;
                }
            }
            catch
            {
                // outline خراب: فهرست بخش‌ها همون یک ردیف می‌مونه
            }
        }

        // بخشِ فعلی (آخرین ردیفی که صفحه‌ش از صفحه‌ی فعلی عقب‌تره) توی فهرست علامت می‌خوره
        private void HighlightPdfOutline(int page)
        {
            if (pdfOutlinePages == null || pdfOutlinePages.Count == 0)
            {
                return;
            }
            int idx = -1;
            for (int i = 0; i < pdfOutlinePages.Count; i++)
            {
                if (pdfOutlinePages[i] <= page)
                {
                    idx = i;
                }
            }
            if (idx >= 0 && idx < listBoxChapters.Items.Count && listBoxChapters.SelectedIndex != idx)
            {
                isProgrammaticSelection = true;
                try
                {
                    listBoxChapters.SelectedIndex = idx;
                    listBoxChapters.ScrollIntoView(listBoxChapters.SelectedItem);
                }
                finally
                {
                    isProgrammaticSelection = false;
                }
            }
        }

        // زوم PDF برای هر کتاب جدا ذخیره می‌شه
        private double ReadPdfZoom()
        {
            double z;
            if (currentLibraryBook != null && !string.IsNullOrEmpty(currentLibraryBook.Id)
                && double.TryParse(AppSettings.Get("PdfZoom_" + currentLibraryBook.Id, ""), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z))
            {
                return z;
            }
            return 0;
        }

        private void SavePdfZoom(string value)
        {
            if (pdfSource == null || currentLibraryBook == null || string.IsNullOrEmpty(currentLibraryBook.Id))
            {
                return;
            }
            double z;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z) && z > 0.3 && z < 5)
            {
                AppSettings.Set("PdfZoom_" + currentLibraryBook.Id, z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        private int pdfPendingPage;

        private DispatcherTimer pdfSaveTimer;

        // تعداد صفحه‌های PDF رو توی کتابخونه ثبت می‌کنه تا درصد پیشرفت و «تمام‌شده» درست کار کنه
        private void OnPdfTotal(int total)
        {
            if (pdfSource == null || total <= 0 || currentLibraryBook == null)
            {
                return;
            }
            pdfTotalPages = total;
            if (currentLibraryBook.TotalChapters != total)
            {
                currentLibraryBook.TotalChapters = total;
                if (currentLibraryBook.LastChapterIndex >= total)
                {
                    currentLibraryBook.LastChapterIndex = total - 1;
                }
                LibraryService.AddOrUpdateBook(currentLibraryBook);
            }
        }

        // صفحه‌ی فعلی PDF: پیشرفت (با تأخیر کوتاه که با هر ورق زدن فایل کتابخونه بازنویسی نشه) و XP هر ۱۰ صفحه
        private void OnPdfPage(int page, int total)
        {
            if (pdfSource == null || currentLibraryBook == null || page < 1)
            {
                return;
            }
            if (total > 0)
            {
                pdfTotalPages = total;
            }
            // عنوان بالای صفحه: صفحه‌ی فعلی از کل
            txtChapterTitle.Text = Loc.F("صفحه {0} از {1}", page, Math.Max(total, page));
            txtChapterPosition.Text = Loc.F("{0} از {1}", page, Math.Max(total, page));
            HighlightPdfOutline(page);
            pdfPendingPage = page;
            if (pdfSaveTimer == null)
            {
                pdfSaveTimer = new DispatcherTimer();
                pdfSaveTimer.Interval = TimeSpan.FromMilliseconds(1500);
                pdfSaveTimer.Tick += (object s, EventArgs e) =>
                {
                    pdfSaveTimer.Stop();
                    FlushPdfProgress();
                };
            }
            pdfSaveTimer.Stop();
            pdfSaveTimer.Start();
            CreditXp(xpTracker.Enter((page - 1) / PdfViewerHost.PagesPerXpUnit));
        }

        private void FlushPdfProgress()
        {
            if (pdfSource == null || currentLibraryBook == null || pdfPendingPage < 1)
            {
                return;
            }
            int idx = pdfPendingPage - 1;
            pdfPendingPage = 0;
            if (pdfTotalPages > 0 && idx >= pdfTotalPages)
            {
                idx = pdfTotalPages - 1;
            }
            if (currentLibraryBook.LastChapterIndex != idx)
            {
                currentLibraryBook.LastChapterIndex = idx;
                LibraryService.AddOrUpdateBook(currentLibraryBook);
            }
        }

        private void CreditXp(int unit)
        {
            if (pdfSource != null)
            {
                if (unit >= 0 && pdfTotalPages > 0 && currentLibraryBook != null)
                {
                    try
                    {
                        XpStore.CreditUnit(xpKey ?? currentLibraryBook.Id, unit, 3000, (pdfTotalPages + PdfViewerHost.PagesPerXpUnit - 1) / PdfViewerHost.PagesPerXpUnit, currentLibraryBook.IsPrivate);
                    }
                    catch
                    {
                    }
                }
                return;
            }
            if (unit < 0 || currentBook == null || currentLibraryBook == null || unit >= currentBook.Chapters.Count)
            {
                return;
            }
            try
            {
                string html;
                using (StreamReader reader = new StreamReader(currentBook.Chapters[unit].FilePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    html = reader.ReadToEnd();
                }
                XpStore.CreditUnit(xpKey ?? currentLibraryBook.Id, unit, XpRank.WordsFromHtml(html), currentBook.Chapters.Count, currentLibraryBook.IsPrivate);
            }
            catch
            {
                // ثبت XP هیچ‌وقت نباید خوندن رو خراب کنه
            }
        }

        private int chapterLoadGen;

        private async void LoadChapterContent(string filePath)
        {
            int myGen = ++chapterLoadGen;
            try
            {
                if (pdfSource != null)
                {
                    docGen++;
                    ShowHtmlPage("");
                    return;
                }
                LibraryService.LogOpen("[Reader] chapter file: " + filePath);
                int chapterIdx = listBoxChapters.SelectedIndex;
                string[] prepared = await Task.Run(() =>
                {
                    string html;
                    using (StreamReader reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    {
                        html = reader.ReadToEnd();
                    }
                    bool isLtr;
                    string body = PrepareChapterBodyStatic(html, null, out isLtr);
                    string dirAttr = ChapterDirAttr(body);
                    return new string[] { body, dirAttr, isLtr ? "1" : "0" };
                });
                if (windowClosed || myGen != chapterLoadGen || currentBook == null)
                {
                    return;
                }
                readerTextIsLtr = (prepared[2] == "1");
                docGen++;
                contFirst = chapterIdx;
                contLast = chapterIdx;
                string bodyContent = "<div class=\"rdr-chap\" data-idx=\"" + chapterIdx + "\"" + prepared[1] + ">" + prepared[0] + "</div>";
                string folderPath = Path.GetDirectoryName(filePath);
                string baseUri = new Uri(folderPath + Path.DirectorySeparatorChar).AbsoluteUri;
                string styledHtml = BuildStyledHtml(baseUri, bodyContent);
                ShowHtmlPage(styledHtml);
                AnimateContentFadeIn();
            }
            catch (Exception ex)
            {
                if (myGen == chapterLoadGen && !windowClosed)
                {
                    DarkMessageBox.Show(Loc.T("خطا در نمایش بخش:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
                }
            }
        }

        // آخرین فونتی که توی صفحه‌ی فعلی تعریف شده (برای اینکه موقع تغییر اندازه‌ی فونت، فایل فونت دوباره فرستاده نشه)
        private string pageFontFamily = "";

        private static string CssQuote(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        }

        private string BuildStyledHtml(string baseUri, string bodyContent)
        {
            ReaderTheme theme = GetCurrentTheme();
            string bgColor = theme.Bg;
            string textColor = theme.Text;
            pageFontFamily = currentFontFamily;
            StringBuilder sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><base href=\"").Append(baseUri).Append("\">");
            sb.Append("<style>html,body{margin:0;padding:0;background-color:").Append(bgColor).Append(";scrollbar-width:none;overflow-anchor:none;}");
            sb.Append("html::-webkit-scrollbar,body::-webkit-scrollbar{width:0;height:0;display:none;}");
            sb.Append(Loc.IsEnglish ? "html{direction:ltr;}body{direction:ltr;text-align:left;font-family:'" : "body{direction:rtl;text-align:right;font-family:'").Append(CssQuote(currentFontFamily)).Append("',Tahoma,sans-serif;font-size:").Append(currentFontSize);
            sb.Append("px;line-height:1.8;padding:16px 24px;background-color:").Append(bgColor).Append(";color:").Append(textColor).Append(";animation:rdrFade .3s ease-out;}");
            sb.Append("@keyframes rdrFade{from{opacity:.3;}to{opacity:1;}}");
            sb.Append("body * { color:inherit !important; }[data-rdr=\"l\"]{direction:ltr;text-align:left;}[data-rdr=\"r\"]{direction:rtl;text-align:right;}");
            sb.Append(".rdr-chap{content-visibility:auto;contain-intrinsic-size:auto 1000px;}img{max-width:95% !important;width:auto !important;height:auto !important;display:block;margin:12px auto;}</style>");
            sb.Append("<style id=\"rdrFontFace\">").Append(BuildFontFaceCss(currentFontFamily)).Append("</style>");
            sb.Append("<style id=\"readerSpacing\">").Append(BuildSpacingCss()).Append("</style>");
            sb.Append("<style id=\"rdrCursor\">").Append(MouseFx.ReaderFxCss).Append("</style>");
            sb.Append("<script>window.__rdrGen=").Append(docGen).Append(";window.__rdrKeys=").Append(BuildShortcutKeyMapJs()).Append(";</script>");
            sb.Append("<script>window.__rdrFn=").Append(ReaderFootnote.Enabled ? "true" : "false").Append(";</script>");
            sb.Append("<script>").Append(ReaderFootnote.PageScript).Append("</script>");
            sb.Append("<script>").Append(ReaderSelect.LabelsScript()).Append("</script>");
            sb.Append("<script>window.__hlData=").Append(MarkStore.HighlightsJs(currentLibraryBook != null ? currentLibraryBook.Id : null)).Append(";</script>");
            sb.Append("<script>").Append(ReaderMarks.PageScript).Append("</script>");
            sb.Append("<script>").Append(ReaderSelect.PageScript).Append("</script>");
            sb.Append("<script>window.__fndHist=").Append(SearchHistoryJs()).Append(";</script>");
            sb.Append("<script>window.__fndL={ph:'").Append(CssQuote(Loc.T("جستجو در کتاب…"))).Append("',none:'").Append(CssQuote(Loc.T("پیدا نشد"))).Append("',book:'").Append(CssQuote(Loc.T("کل کتاب:"))).Append("',hint:'").Append(CssQuote(Loc.T("عبارت رو بنویس تا لیست نتیجه‌ها بیاد"))).Append("'};</script>");
            sb.Append("<script>").Append(ReaderFind.PageScript).Append("</script>");
            sb.Append("<script>(function(){");
            sb.Append("function post(m){try{window.chrome.webview.postMessage(m);}catch(x){}}");
            sb.Append("document.addEventListener('keydown',function(e){var k=e.keyCode;");
            sb.Append("if(k==27||k==122){e.preventDefault();post('k|'+k);return;}");
            sb.Append("if(k==16||k==17||k==18){return;}");
            sb.Append("var cc=e.ctrlKey?1:0,ss=e.shiftKey?1:0,aa=e.altKey?1:0;");
            sb.Append("if(window.__rdrKeys&&window.__rdrKeys[k+':'+cc+ss+aa]){e.preventDefault();post('c|'+k+'|'+cc+'|'+ss+'|'+aa);}");
            sb.Append("},true);");
            sb.Append("document.addEventListener('contextmenu',function(e){var t=e.target;if(t&&t.tagName=='IMG'&&t.src){e.preventDefault();post('i|'+encodeURIComponent(t.src));}},true);");
            sb.Append("document.addEventListener('click',function(e){var a=e.target;while(a&&a.tagName!='A'){a=a.parentNode;}if(!a||!a.getAttribute){return;}var h=a.getAttribute('href');if(!h){return;}if(/^(https?|mailto|tel|javascript):/i.test(h)){e.preventDefault();return;}e.preventDefault();");
            sb.Append("if(h.charAt(0)=='#'){var cc=a.closest?a.closest('.rdr-chap'):null;post('la|'+(cc?cc.getAttribute('data-idx'):'-1')+'|'+encodeURIComponent(h.substring(1)));return;}");
            sb.Append("post('lk|'+encodeURIComponent(a.href));},true);");
            sb.Append("window.__rdrPos=function(){try{var d=document.documentElement,b=document.body;var st=Math.max(d.scrollTop||0,b.scrollTop||0);var cs=document.querySelectorAll('.rdr-chap');var best=null;for(var i=0;i<cs.length;i++){if(cs[i].offsetTop<=st+4){best=cs[i];}}if(!best){return '';}var h=best.offsetHeight||1;var fr=(st-best.offsetTop)/h;if(fr<0){fr=0;}if(fr>0.999){fr=0.999;}return best.getAttribute('data-idx')+'|'+fr.toFixed(4);}catch(x){return '';}};");
            sb.Append("window.__rdrRestore=function(i,fr){try{var c=document.querySelector('.rdr-chap[data-idx=\"'+i+'\"]');if(!c){return false;}var y=c.offsetTop+(c.offsetHeight*fr);document.documentElement.scrollTop=y;document.body.scrollTop=y;return true;}catch(x){}return false;};");
            sb.Append("window.__rdrGoAnchor=function(i,f){try{var c=document.querySelector('.rdr-chap[data-idx=\"'+i+'\"]');var t=null;if(f){var l=(c||document).querySelectorAll('[id],[name]');for(var k=0;k<l.length;k++){if(l[k].id==f||l[k].getAttribute('name')==f){t=l[k];break;}}}if(!t){t=c;}if(t){t.scrollIntoView({behavior:'smooth',block:'start'});return true;}}catch(x){}return false;};");
            sb.Append("var lt=-1,lh=-1,lc=-1,lr=-1,sLast=0,sDeb=0;");
            sb.Append("function postS(force){try{var d=document.documentElement,b=document.body;var t=Math.round(Math.max(d.scrollTop||0,b.scrollTop||0)),h=Math.max(d.scrollHeight||0,b.scrollHeight||0),c=d.clientHeight||b.clientHeight||0;");
            sb.Append("if(h>c){lr=t/(h-c);}if(t!=lt||h!=lh||c!=lc){var now=Date.now();if(!force&&now-sLast<200){clearTimeout(sDeb);sDeb=setTimeout(function(){postS(true);},150);return;}sLast=now;clearTimeout(sDeb);sDeb=0;lt=t;lh=h;lc=c;post('s|'+t+'|'+h+'|'+c);}}catch(x){}}");
            sb.Append("function r(){postS(false);}");
            sb.Append("window.__rdrChapSig='';window.__rdrChapCache=[];window.__rdrInvalidateChaps=function(){window.__rdrChapSig='';window.__rdrChapCache=[];};");
            sb.Append("window.__rdrGetChaps=function(){var d=document.documentElement,b=document.body;var cs=b.querySelectorAll('.rdr-chap');var sh=Math.max(d.scrollHeight||0,b.scrollHeight||0),ch=d.clientHeight||window.innerHeight||0;var sig=sh+'|'+ch+'|'+cs.length;if(sig!==window.__rdrChapSig){window.__rdrChapSig=sig;var a=[];for(var i=0;i<cs.length;i++){a.push([cs[i].offsetTop,parseInt(cs[i].getAttribute('data-idx'),10)]);}window.__rdrChapCache=a;}return {sh:sh,ch:ch,a:window.__rdrChapCache};};");
            sb.Append("function z(){window.__rdrInvalidateChaps();try{if(window.__rdrNoZ){postS(true);return;}if(lr>=0){var d=document.documentElement,b=document.body;var h=Math.max(d.scrollHeight||0,b.scrollHeight||0),c=d.clientHeight||b.clientHeight||0;var nt=Math.round(lr*Math.max(h-c,0));d.scrollTop=nt;b.scrollTop=nt;}}catch(x){}postS(true);}");
            sb.Append("var raf=0;function rs(){if(raf)return;raf=requestAnimationFrame(function(){raf=0;postS(false);});}window.addEventListener('scroll',rs,{passive:true});window.addEventListener('resize',z,{passive:true});setTimeout(function(){postS(true);},120);setTimeout(function(){postS(true);},600);");
            sb.Append("})();</script></head><body>").Append(bodyContent).Append("</body></html>");
            return sb.ToString();
        }

        // انیمیشن ظاهر شدن حالا داخل خود صفحه (CSS) انجام می‌شه؛ روی WebView2 انیمیشن Opacity اثر نداره
        private void AnimateContentFadeIn()
        {
        }

        private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(1500);
        private static readonly Regex rxScript = new Regex("<script[\\s\\S]*?</script\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxImgDecoding = new Regex("<img\\b(?![^>]*\\bdecoding=)", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxTagOpen = new Regex("<(?![/!?])([a-zA-Z][a-zA-Z0-9:_-]*)[^>]*>", RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxSizeAttr = new Regex("\\s(width|height)\\s*=\\s*(\"[^\"]*\"|'[^']*'|[^\\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxStyleScript = new Regex("<(style|script)[\\s\\S]*?</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxAnyTag = new Regex("<[^>]*>", RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxDirAttr = new Regex("\\s(dir|data-rdr)\\s*=\\s*(\"[^\"]*\"|'[^']*'|[^\\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxBlockInner = new Regex("<(p|h[1-6]|dd|dt|figcaption|caption)\\b([^>]*?)(?<!/)>([\\s\\S]*?)</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxDivLeaf = new Regex("<(div)\\b([^>]*?)(?<!/)>((?:(?!<div\\b|</div|<p\\b|<h[1-6]\\b|<ul\\b|<ol\\b|<table\\b|<blockquote\\b)[\\s\\S])*?)</div\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);
        private static readonly Regex rxContainerBlock = new Regex("<(ul|ol|blockquote)\\b([^>]*?)(?<!/)>([\\s\\S]*?)</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled, RxTimeout);

        // اسکریپت‌های داخل خود کتاب اجرا نشن (امنیت و جلوگیری از پنجره‌ی خطای اسکریپت)
        private static string StripScripts(string html)
        {
            try { return rxScript.Replace(html, ""); }
            catch (RegexMatchTimeoutException) { return html; }
        }

        // ---- آماده‌سازی متن بخش: عکس‌ها و اندازه‌ها ----
        private static readonly System.Collections.Generic.HashSet<string> svgTagNames = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "svg", "image", "use", "symbol", "pattern", "mask", "g", "defs", "rect", "circle", "ellipse",
            "line", "polygon", "polyline", "path", "clippath", "filter", "foreignobject"
        };


        private static string PrepareChapterBodyStatic(string html, string absoluteFolder, out bool isLtr)
        {
            string body = StripScripts(ExtractBodyStatic(html));
            body = ConvertSvgImages(body);
            // عکس‌ها بیرون از ترد اصلی دیکد بشن و تنبل بارگذاری بشن تا فصل‌های سنگین لگ نزنن
            try { body = rxImgDecoding.Replace(body, "<img decoding=\"async\" loading=\"lazy\""); } catch (RegexMatchTimeoutException) { }
            try { body = rxTagOpen.Replace(body, StripSizeAttributes); } catch (RegexMatchTimeoutException) { }
            if (absoluteFolder != null)
            {
                body = MakeImageSourcesAbsolute(body, absoluteFolder);
            }
            int bodyDir = DetectDirection(HtmlToPlainText(body));
            isLtr = (bodyDir == 1);
            body = ApplyTextDirection(body);
            return body;
        }

        // از همه‌ی تگ‌ها width و height رو برمی‌داره، به جز تگ‌های SVG (وگرنه عکس‌های SVG محو می‌شن)
        private static string StripSizeAttributes(Match m)
        {
            string name = m.Groups[1].Value;
            if (svgTagNames.Contains(name))
            {
                return m.Value;
            }
            return rxSizeAttr.Replace(m.Value, "");
        }

        // جلد یا عکس‌هایی که با <svg><image/></svg> گذاشته شدن رو به <img> ساده تبدیل می‌کنه
        private static string ConvertSvgImages(string html)
        {
            return Regex.Replace(
                html,
                "<svg\\b[^>]*>\\s*(?:<g\\b[^>]*>\\s*)?<image\\b[^>]*?>\\s*(?:</image>\\s*)?(?:</g>\\s*)?</svg>",
                delegate (Match m)
                {
                    Match href = Regex.Match(m.Value, "<image\\b[^>]*?\\b(?:xlink:)?href\\s*=\\s*[\"']([^\"']+)[\"']", RegexOptions.IgnoreCase);
                    if (!href.Success)
                    {
                        return m.Value;
                    }
                    return "<img src=\"" + href.Groups[1].Value + "\" />";
                },
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }

        // مسیر عکس‌ها رو کامل می‌کنه تا بخش‌های پوشه‌های مختلف توی حالت پیوسته عکسشون گم نشه
        private static string MakeImageSourcesAbsolute(string html, string folder)
        {
            Uri baseFolder;
            try
            {
                baseFolder = new Uri(folder + Path.DirectorySeparatorChar);
            }
            catch
            {
                return html;
            }
            return Regex.Replace(
                html,
                "(<img\\b[^>]*?\\ssrc\\s*=\\s*)([\"'])([^\"']*)\\2",
                delegate (Match m)
                {
                    string src = m.Groups[3].Value;
                    string lower = src.ToLowerInvariant();
                    if (lower.Length == 0 || lower.StartsWith("data:") || lower.StartsWith("http:") || lower.StartsWith("https:")
                        || lower.StartsWith("file:") || lower.StartsWith("//") || lower.StartsWith("about:"))
                    {
                        return m.Value;
                    }
                    try
                    {
                        string abs = new Uri(baseFolder, src).AbsoluteUri;
                        return m.Groups[1].Value + m.Groups[2].Value + abs + m.Groups[2].Value;
                    }
                    catch
                    {
                        return m.Value;
                    }
                },
                RegexOptions.IgnoreCase);
        }

        private static string ExtractBodyStatic(string html)
        {
            int bodyStart = html.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
            int bodyEnd = html.IndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (bodyStart >= 0 && bodyEnd > bodyStart)
            {
                int tagCloseIndex = html.IndexOf('>', bodyStart);
                if (tagCloseIndex >= 0 && tagCloseIndex < bodyEnd)
                {
                    return html.Substring(tagCloseIndex + 1, bodyEnd - tagCloseIndex - 1);
                }
            }
            return html;
        }

        private static System.Collections.Generic.List<string> persianFontNames = null;

        private static System.Collections.Generic.List<string> otherFontNames = null;

        // حداکثر تعداد فونتی که توی لیست نشون داده می‌شه (برای سنگین نشدن برنامه). بقیه با جستجو پیدا می‌شن.
        private const int MaxFontItems = 100;

        private void PopulateFontList()
        {
            RefreshFontList();
        }

        // فهرست فونت‌های سیستم یک‌بار ساخته و بین همه‌ی پنجره‌های خوانش نگه داشته می‌شه (تا باز شدن کتاب‌ها سریع‌تر بشه)
        public static void PreloadFonts()
        {
            try
            {
                LoadFontNames();
            }
            catch
            {
            }
        }

        private static void LoadFontNames()
        {
            if (persianFontNames != null)
            {
                return;
            }
            persianFontNames = new System.Collections.Generic.List<string>();
            otherFontNames = new System.Collections.Generic.List<string>();

            string[] persianHints = new string[]
            {
            "Nazanin", "Koodak", "Titr", "Mitra", "Yekan", "Lotus", "Traffic", "Zar", "Homa",
            "Vazir", "IRAN", "Sahel", "Samim", "Shabnam", "Tanha", "Parastoo", "Estedad",
            "Lalezar", "Arabic", "Naskh", "Nastaliq", "Amiri", "Scheherazade", "Lateef",
            "Majalla", "Tahoma"
            };

            foreach (FontFamily family in Fonts.SystemFontFamilies)
            {
                string name = family.Source;
                bool isPersian = name.StartsWith("B ", StringComparison.Ordinal);
                if (!isPersian)
                {
                    foreach (string hint in persianHints)
                    {
                        if (name.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            isPersian = true;
                            break;
                        }
                    }
                }
                if (isPersian)
                {
                    persianFontNames.Add(name);
                }
                else
                {
                    otherFontNames.Add(name);
                }
            }

            persianFontNames.Sort(StringComparer.CurrentCultureIgnoreCase);
            otherFontNames.Sort(StringComparer.CurrentCultureIgnoreCase);
        }

        private void RefreshFontList()
        {
            LoadFontNames();

            bool previousLoadingFlag = isLoadingBookSettings;
            isLoadingBookSettings = true;

            string filter = (txtFontSearch == null) ? "" : txtFontSearch.Text.Trim();
            cmbFontFamily.Items.Clear();

            // اول فونت‌های پیشنهادی، بعد فونت‌های شخصی، بعد فونت‌های سیستمی
            bool recommendedSectionShown = AddRecommendedFontsSection(filter);
            bool customSectionShown = AddCustomFontsSection(filter);
            if (customSectionShown || recommendedSectionShown)
            {
                cmbFontFamily.Items.Add(MakeInfoItem(Loc.T("فونت‌های سیستمی"), true));
            }

            int count = 0;
            AddFontsToList(persianFontNames, filter, ref count);
            AddFontsToList(otherFontNames, filter, ref count);

            foreach (object entry in (IEnumerable)cmbFontFamily.Items)
            {
                ComboBoxItem item = entry as ComboBoxItem;
                if (item == null || item.Tag == null)
                {
                    continue; // عنوان بخش‌ها و پیام خالی بودن
                }
                if (item.Tag.ToString() == currentFontFamily)
                {
                    cmbFontFamily.SelectedItem = item;
                    break;
                }
            }

            isLoadingBookSettings = previousLoadingFlag;
        }

        /// <summary>
        /// بخش «فونت شخصی» رو بالای لیست می‌ذاره. اگه کاربر فونت شخصی نداشته باشه پیام «فونتی اضافه نشده» نشون می‌ده.
        /// وقتی جستجو فعاله و هیچ فونت شخصی‌ای نمی‌خونه، بخش کلاً نمایش داده نمی‌شه. اگه بخش نشون داده بشه true برمی‌گردونه.
        /// </summary>
        private bool AddCustomFontsSection(string filter)
        {
            System.Collections.Generic.List<CustomFontInfo> available = new System.Collections.Generic.List<CustomFontInfo>();
            foreach (CustomFontInfo f in CustomFontService.GetAll())
            {
                if (f.IsAvailable)
                {
                    available.Add(f);
                }
            }

            if (available.Count == 0)
            {
                if (filter.Length > 0)
                {
                    return false;
                }
                cmbFontFamily.Items.Add(MakeInfoItem(Loc.T("فونت شخصی"), true));
                cmbFontFamily.Items.Add(MakeInfoItem(Loc.T("فونتی اضافه نشده"), false));
                return true;
            }

            System.Collections.Generic.List<CustomFontInfo> matches = new System.Collections.Generic.List<CustomFontInfo>();
            foreach (CustomFontInfo f in available)
            {
                if (filter.Length == 0 || f.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    matches.Add(f);
                }
            }
            if (matches.Count == 0)
            {
                return false;
            }

            cmbFontFamily.Items.Add(MakeInfoItem(Loc.T("فونت شخصی"), true));
            foreach (CustomFontInfo f in matches)
            {
                cmbFontFamily.Items.Add(MakeCustomFontItem(f));
            }
            return true;
        }

        /// <summary>بخش «فونت پیشنهادی» (بی کودک و وزیرمتن) بالای لیست. اگه بخش نشون داده بشه true برمی‌گردونه.</summary>
        private bool AddRecommendedFontsSection(string filter)
        {
            System.Collections.Generic.List<RecommendedFontInfo> shown = new System.Collections.Generic.List<RecommendedFontInfo>();
            foreach (RecommendedFontInfo f in RecommendedFontService.GetAll())
            {
                // فونت همراه برنامه نیست و روی سیستم هم نصب نیست: نشون نده
                if (f.PreviewFolder == null && !IsSystemFontName(f.FamilyName))
                {
                    continue;
                }
                if (filter.Length > 0
                    && f.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && f.FamilyName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                shown.Add(f);
            }
            if (shown.Count == 0)
            {
                return false;
            }
            cmbFontFamily.Items.Add(MakeInfoItem(Loc.T("فونت پیشنهادی"), true));
            foreach (RecommendedFontInfo f in shown)
            {
                cmbFontFamily.Items.Add(MakeRecommendedFontItem(f));
            }
            return true;
        }

        private ComboBoxItem MakeRecommendedFontItem(RecommendedFontInfo info)
        {
            ComboBoxItem item = new ComboBoxItem();
            item.Content = info.DisplayName;
            item.Tag = info.FamilyName;
            try
            {
                if (info.PreviewFolder != null)
                {
                    item.FontFamily = new FontFamily(new Uri(info.PreviewFolder), "./#" + info.FamilyName);
                }
                else
                {
                    item.FontFamily = new FontFamily(info.FamilyName);
                }
            }
            catch { }
            return item;
        }

        private bool IsSystemFontName(string name)
        {
            LoadFontNames();
            foreach (string n in persianFontNames)
            {
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (string n in otherFontNames)
            {
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>آیتم غیرقابل‌انتخاب: عنوان بخش یا پیام توضیحی.</summary>
        private ComboBoxItem MakeInfoItem(string text, bool isHeader)
        {
            ComboBoxItem item = new ComboBoxItem();
            item.Content = text;
            item.IsEnabled = false;
            item.Focusable = false;
            item.Cursor = Cursors.Arrow;
            item.FontSize = isHeader ? 11 : 12;
            item.FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal;
            item.SetResourceReference(Control.ForegroundProperty, isHeader ? "AccentColor" : "TextMuted");
            return item;
        }

        /// <summary>آیتم فونت شخصی: اسم دلخواه کاربر نمایش داده می‌شه و اسم داخلی فونت توی Tag می‌مونه.</summary>
        private ComboBoxItem MakeCustomFontItem(CustomFontInfo info)
        {
            ComboBoxItem item = new ComboBoxItem();
            item.Content = info.Name;
            item.Tag = info.FamilyName;
            item.DataContext = info; // برای پیدا کردن فونتی که باید حذف بشه

            Style deleteStyle = TryFindResource("CustomFontItemStyle") as Style;
            if (deleteStyle != null)
            {
                item.Style = deleteStyle;
            }
            item.AddHandler(Button.ClickEvent, new RoutedEventHandler(CustomFontDelete_Click));

            try
            {
                item.FontFamily = new FontFamily(new Uri(CustomFontService.GetPreviewFolder(info)), "./#" + info.FamilyName);
            }
            catch { }
            return item;
        }
        private void CustomFontDelete_Click(object sender, RoutedEventArgs e)
        {
            Button btn = e.OriginalSource as Button;
            if (btn == null || btn.Name != "PART_Delete")
            {
                return;
            }
            e.Handled = true;

            ComboBoxItem item = sender as ComboBoxItem;
            CustomFontInfo info = (item == null) ? null : item.DataContext as CustomFontInfo;
            if (info == null)
            {
                return;
            }

            cmbFontFamily.IsDropDownOpen = false;
            DeleteCustomFont(info);
        }

        /// <summary>آیا موس الان روی آیکون حذف (سطل زباله) کنار یک فونت شخصی هست؟</summary>
        private bool IsMouseOverDeleteButton()
        {
            DependencyObject node = Mouse.DirectlyOver as DependencyObject;
            while (node != null)
            {
                Button b = node as Button;
                if (b != null && b.Name == "PART_Delete")
                {
                    return true;
                }
                if (node is Visual)
                {
                    node = VisualTreeHelper.GetParent(node);
                }
                else
                {
                    node = LogicalTreeHelper.GetParent(node);
                }
            }
            return false;
        }

        private void DeleteCustomFont(CustomFontInfo info)
        {
            MessageBoxResult answer = DarkMessageBox.Show(
                Loc.F("فونت «{0}» حذف بشه؟\nاین کار قابل برگشت نیست.", info.Name),
                Loc.T("حذف فونت شخصی"), MessageBoxButton.YesNo, MessageBoxImage.Exclamation);
            if (answer != MessageBoxResult.Yes)
            {
                RefreshFontList(); // انتخاب فونت فعلی رو دوباره درست نشون بده
                return;
            }

            bool wasInUse = string.Equals(currentFontFamily, info.FamilyName, StringComparison.OrdinalIgnoreCase);
            string previousFamily = currentFontFamily;

            // اول متن کتاب رو از این فونت جدا می‌کنیم تا مرورگر داخلی فایل رو آزاد کنه
            if (wasInUse)
            {
                currentFontFamily = "Tahoma";
                ReloadCurrentChapterWithNewStyle();
            }

            try
            {
                CustomFontService.Remove(info.Name);
            }
            catch (Exception ex)
            {
                if (wasInUse)
                {
                    currentFontFamily = previousFamily;
                    ReloadCurrentChapterWithNewStyle();
                }
                DarkMessageBox.Show(Loc.T("حذف فونت انجام نشد:\n") + ex.Message, "فونت شخصی", MessageBoxButton.OK, MessageBoxImage.Hand);
                RefreshFontList();
                return;
            }

            // اگه یک فونت شخصی دیگه با همین اسم داخلی هست، فونت فعال هنوز قابل استفاده‌ست
            if (wasInUse)
            {
                foreach (CustomFontInfo other in CustomFontService.GetAll())
                {
                    if (other.IsAvailable && string.Equals(other.FamilyName, info.FamilyName, StringComparison.OrdinalIgnoreCase))
                    {
                        currentFontFamily = previousFamily;
                        ReloadCurrentChapterWithNewStyle();
                        wasInUse = false;
                        break;
                    }
                }
            }

            RefreshFontList();
            if (wasInUse)
            {
                SaveBookSettings();
            }
        }

        private bool IsFontAvailable(string name)
        {
            LoadFontNames();
            foreach (string n in persianFontNames)
            {
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (string n in otherFontNames)
            {
                if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (CustomFontInfo f in CustomFontService.GetAll())
            {
                if (f.IsAvailable && string.Equals(f.FamilyName, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (RecommendedFontInfo r in RecommendedFontService.GetAll())
            {
                if (r.PreviewFolder != null && string.Equals(r.FamilyName, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        private void AddFontsToList(System.Collections.Generic.List<string> names, string filter, ref int count)
        {
            foreach (string fontName in names)
            {
                bool matches = (filter.Length == 0) || (fontName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
                if (!matches)
                {
                    continue;
                }
                // فونت فعلی کتاب همیشه نشون داده می‌شه، حتی اگه از سقف رد بشه
                if (count >= MaxFontItems && fontName != currentFontFamily)
                {
                    continue;
                }
                cmbFontFamily.Items.Add(MakeFontItem(fontName));
                count++;
            }
        }

        private ComboBoxItem MakeFontItem(string fontName)
        {
            ComboBoxItem item = new ComboBoxItem();
            item.Content = fontName;
            item.Tag = fontName;
            item.FontFamily = new FontFamily(fontName);
            return item;
        }

        private void txtFontSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (cmbFontFamily == null)
            {
                return;
            }
            if (!IsFontAvailable(currentFontFamily))
            {
                currentFontFamily = "Tahoma";
            }
            RefreshFontList();
            if (txtFontSearch.Text.Trim().Length > 0)
            {
                cmbFontFamily.IsDropDownOpen = true;
            }
        }
        private void btnAddFont_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = Loc.T("انتخاب فایل فونت");
            dlg.Filter = Loc.T("فایل فونت") + " (*.ttf;*.otf)|*.ttf;*.otf";
            if (dlg.ShowDialog() != true)
            {
                return;
            }

            // پیشنهاد اولیه برای اسم: همون اسم فایل
            string suggestedName = Path.GetFileNameWithoutExtension(dlg.FileName);

            while (true)
            {
                string name = DarkMessageBox.Prompt(Loc.T("اسم فونت رو وارد کن (فارسی یا انگلیسی):"), Loc.T("افزودن فونت شخصی"), suggestedName);
                if (name == null)
                {
                    return; // انصراف
                }

                try
                {
                    CustomFontInfo added = CustomFontService.Add(dlg.FileName, name);
                    currentFontFamily = added.FamilyName;
                    RefreshFontList();
                    ReloadCurrentChapterWithNewStyle();
                    SaveBookSettings();
                    DarkMessageBox.Show(Loc.F("فونت «{0}» ذخیره شد.", added.Name), "فونت شخصی");
                    return;
                }
                catch (FontNameException ex)
                {
                    // مشکل از اسم بود: خطا رو نشون بده و دوباره همون اسم رو برای اصلاح باز کن
                    DarkMessageBox.Show(ex.Message, Loc.T("فونت شخصی"));
                    suggestedName = name;
                }
                catch (ArgumentException ex)
                {
                    // مشکل از خود فایل بود: اسم رو دوباره نپرس
                    DarkMessageBox.Show(ex.Message, Loc.T("فونت شخصی"));
                    return;
                }
            }
        }
        private void cmbFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ComboBoxItem selected = cmbFontFamily.SelectedItem as ComboBoxItem;
            if (!isLoadingBookSettings && selected != null && selected.Tag != null)
            {
                // اگه کاربر روی آیکون حذف کلیک کرده، این «انتخاب» نیست؛ نباید فونت عوض بشه
                if (IsMouseOverDeleteButton())
                {
                    return;
                }
                currentFontFamily = selected.Tag.ToString();
                ReloadCurrentChapterWithNewStyle();
                SaveBookSettings();
            }
        }

        // وقتی سایز به کف یا سقف می‌رسه، به‌جای بی‌صدا موندن روی همان عدد، حد مجاز رو
        // چند ثانیه کنار دکمه‌های سایز نشون می‌ده (هم‌ارز پیام اندروید)
        private void ShowFontLimitNotice(bool isMin)
        {
            txtFontNotice.Text = isMin
                ? Loc.F("کمترین سایز فونت مجاز {0} است", MinFontSize)
                : Loc.F("بیشترین سایز فونت مجاز {0} است", MaxFontSize);
            if (fontNoticeTimer == null)
            {
                fontNoticeTimer = new DispatcherTimer();
                fontNoticeTimer.Interval = TimeSpan.FromSeconds(3.0);
                fontNoticeTimer.Tick += (object s, EventArgs e) =>
                {
                    fontNoticeTimer.Stop();
                    txtFontNotice.Text = "";
                };
            }
            fontNoticeTimer.Stop();
            fontNoticeTimer.Start();
        }

        // سایز فونت رو (بین حداقل و حداکثر) اعمال و ذخیره می‌کنه
        private void ApplyFontSize(int size)
        {
            if (size < MinFontSize)
            {
                size = MinFontSize;
                ShowFontLimitNotice(true);
            }
            if (size > MaxFontSize)
            {
                size = MaxFontSize;
                ShowFontLimitNotice(false);
            }
            txtFontSize.Text = size.ToString();
            if (size == currentFontSize)
            {
                return;
            }
            currentFontSize = size;
            ReloadCurrentChapterWithNewStyle();
            SaveBookSettings();
        }

        private void btnFontIncrease_Click(object sender, RoutedEventArgs e)
        {
            if (pdfSource != null)
            {
                RunScriptAsync("window.__pdfZoomBy&&window.__pdfZoomBy(0.1);");
                return;
            }
            ApplyFontSize(currentFontSize + 2);
        }

        private void btnFontDecrease_Click(object sender, RoutedEventArgs e)
        {
            if (pdfSource != null)
            {
                RunScriptAsync("window.__pdfZoomBy&&window.__pdfZoomBy(-0.1);");
                return;
            }
            ApplyFontSize(currentFontSize - 2);
        }

        // فقط رقم‌ها رو نگه می‌داره (هر نوع رقمی: انگلیسی، فارسی، عربی) و به رقم انگلیسی تبدیل می‌کنه
        private static string NormalizeDigits(string text)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsDigit(c))
                {
                    sb.Append((int)char.GetNumericValue(c));
                }
            }
            return sb.ToString();
        }

        // عددی که کاربر توی کادر سایز نوشته رو اعمال می‌کنه؛ اگه عدد نبود، سایز قبلی برمی‌گرده
        private void CommitFontSizeText()
        {
            int value;
            if (int.TryParse(NormalizeDigits(txtFontSize.Text.Trim()), out value))
            {
                ApplyFontSize(value);
            }
            else
            {
                txtFontSize.Text = currentFontSize.ToString();
            }
        }

        private void txtFontSize_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                if (!char.IsDigit(c))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        private void txtFontSize_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitFontSizeText();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                txtFontSize.Text = currentFontSize.ToString();
                Keyboard.ClearFocus();
                e.Handled = true;
            }
        }

        private void txtFontSize_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitFontSizeText();
        }

        // ---------- تنظیمات فاصله‌ها (فاز ۳) ----------

        private double lineHeight = 1.8;

        private int sideMargin = 24;

        private double paragraphSpacing = 0;

        private bool isLoadingSpacing = true;

        private DateTime spacingPopupClosedAt = DateTime.MinValue;

        private double ReadSpacingSetting(string key, double defaultValue, double min, double max)
        {
            double v;
            string text = AppSettings.Get(key, defaultValue.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
            {
                return defaultValue;
            }
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        private void LoadSpacingSettings()
        {
            isLoadingSpacing = true;
            lineHeight = ReadSpacingSetting("LineHeight", 1.8, 1.2, 3.0);
            sideMargin = (int)Math.Round(ReadSpacingSetting("SideMargin", 24, 0, 160));
            paragraphSpacing = ReadSpacingSetting("ParagraphSpacing", 0, 0, 2.5);
            sldLineHeight.Value = lineHeight;
            sldSideMargin.Value = sideMargin;
            sldParagraph.Value = paragraphSpacing;
            UpdateSpacingLabels();
            isLoadingSpacing = false;
        }

        // فاصله‌های متن برای هر کتاب جدا ذخیره می‌شه
        private void SaveSpacingSettings()
        {
            if (currentLibraryBook == null)
            {
                return;
            }
            currentLibraryBook.LineHeight = lineHeight;
            currentLibraryBook.SideMargin = sideMargin;
            currentLibraryBook.ParagraphSpacing = paragraphSpacing;
            LibraryService.AddOrUpdateBook(currentLibraryBook);
        }

        // فاصله‌های ذخیره‌شده‌ی همین کتاب رو می‌خونه؛ اگه هنوز چیزی ذخیره نشده، از مقدارهای قبلی برنامه شروع می‌کنه
        private void LoadSpacingForBook(Book book)
        {
            if (book == null || book.LineHeight <= 0.0)
            {
                LoadSpacingSettings();
                return;
            }
            isLoadingSpacing = true;
            lineHeight = Math.Max(1.2, Math.Min(3.0, book.LineHeight));
            sideMargin = Math.Max(0, Math.Min(160, book.SideMargin));
            paragraphSpacing = Math.Max(0.0, Math.Min(2.5, book.ParagraphSpacing));
            sldLineHeight.Value = lineHeight;
            sldSideMargin.Value = sideMargin;
            sldParagraph.Value = paragraphSpacing;
            UpdateSpacingLabels();
            isLoadingSpacing = false;
        }

        private void UpdateSpacingLabels()
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            txtLineHeightVal.Text = lineHeight.ToString("0.0", inv);
            txtSideMarginVal.Text = sideMargin.ToString(inv);
            txtParagraphVal.Text = (paragraphSpacing <= 0) ? Loc.T("پیش‌فرض") : paragraphSpacing.ToString("0.0", inv);
        }

        /// <summary>CSS فاصله‌ها: هم موقع ساخت صفحه و هم موقع تغییر زنده استفاده می‌شه.</summary>
        // ---- جهت متن (فارسی راست‌به‌چپ / انگلیسی چپ‌به‌راست) ----
        // 0 = حرفی نیست، 1 = لاتین بیشتره (LTR)، 2 = عربی/فارسی بیشتره (RTL)
        private static int DetectDirection(string text)
        {
            int latin = 0;
            int rtl = 0;
            foreach (char c in text)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '\u00C0' && c <= '\u024F' && c != '\u00D7' && c != '\u00F7'))
                {
                    latin++;
                }
                else if ((c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                {
                    rtl++;
                }
            }
            if (latin == 0 && rtl == 0)
            {
                return 0;
            }
            return (latin > rtl) ? 1 : 2;
        }

        private static string HtmlToPlainText(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return "";
            }
            string sample = html.Length > 200000 ? html.Substring(0, 200000) : html;
            string t;
            try { t = rxStyleScript.Replace(sample, " "); } catch (RegexMatchTimeoutException) { t = sample; }
            try { t = rxAnyTag.Replace(t, " "); } catch (RegexMatchTimeoutException) { }
            return WebUtility.HtmlDecode(t);
        }

        private static bool IsLatinText(string text)
        {
            return DetectDirection(text) == 1;
        }

        // برای کل بخش: جهت اصلی رو از روی اکثریت حروف تعیین می‌کنه
        private static string ChapterDirAttr(string bodyHtml)
        {
            int d = DetectDirection(HtmlToPlainText(bodyHtml));
            if (d == 1)
            {
                return " dir=\"ltr\" data-rdr=\"l\"";
            }
            return " dir=\"rtl\" data-rdr=\"r\"";
        }

        // جهت کل بخش (فقط موقع ApplyTextDirection ست می‌شه): وقتی بخش فارسیه، پاراگراف با چند کلمه‌ی لاتین چپ‌چین نشه
        [ThreadStatic]
        private static bool chapterIsRtl;

        // توی بخش فارسی: پاراگراف فقط وقتی LTR می‌شه که حرف فارسی نداشته باشه، یا با لاتین شروع بشه و دست‌کم ۸۰٪ حروفش لاتین باشه
        private static int DetectParagraphInRtlChapter(string text)
        {
            int latin = 0;
            int rtl = 0;
            int firstKind = 0;
            foreach (char c in text)
            {
                int kind = 0;
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '\u00C0' && c <= '\u024F' && c != '\u00D7' && c != '\u00F7'))
                {
                    latin++;
                    kind = 1;
                }
                else if ((c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF'))
                {
                    rtl++;
                    kind = 2;
                }
                if (firstKind == 0)
                {
                    firstKind = kind;
                }
            }
            if (latin == 0 && rtl == 0)
            {
                return 0;
            }
            if (rtl == 0)
            {
                return 1;
            }
            return (firstKind == 1 && latin >= 0.8 * (latin + rtl)) ? 1 : 2;
        }

        private static readonly Regex latinRunRegex = new Regex(
            "&[#a-zA-Z0-9]+;|[A-Za-z\u00C0-\u024F][A-Za-z\u00C0-\u024F0-9'\u2019\\-]*(?:[ \u00A0][A-Za-z\u00C0-\u024F0-9'\u2019\\-]+)*",
            RegexOptions.Compiled);

        // عبارت‌های لاتین داخل پاراگراف فارسی رو با <bdi> ایزوله می‌کنه تا جهت خط فارسی سمت راست بمونه
        // و پرانتز و گیومه‌ی دور عبارت انگلیسی برعکس نشن (تگ‌ها و موجودیت‌هایی مثل &nbsp; دست نمی‌خورن)
        private static string IsolateLatinRuns(string inner)
        {
            string[] parts = Regex.Split(inner, "(<[^>]*>)");
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0 || parts[i][0] == '<')
                {
                    continue;
                }
                parts[i] = latinRunRegex.Replace(parts[i], (Match lm) => lm.Value[0] == '&' ? lm.Value : "<bdi>" + lm.Value + "</bdi>");
            }
            return string.Concat(parts);
        }

        private static string StampDirection(Match m)
        {
            string tag = m.Groups[1].Value;
            string attrs = m.Groups[2].Value;
            string inner = m.Groups[3].Value;
            string plain = HtmlToPlainText(inner);
            int d = chapterIsRtl ? DetectParagraphInRtlChapter(plain) : DetectDirection(plain);
            if (d == 0)
            {
                return m.Value;
            }
            if (d == 2 && inner.IndexOf("<bdi", StringComparison.OrdinalIgnoreCase) < 0)
            {
                inner = IsolateLatinRuns(inner);
            }
            attrs = rxDirAttr.Replace(attrs, "");
            string stamp = (d == 1) ? " dir=\"ltr\" data-rdr=\"l\"" : " dir=\"rtl\" data-rdr=\"r\"";
            return "<" + tag + attrs + stamp + ">" + inner + "</" + tag + ">";
        }

        // به هر پاراگراف/تیتر/لیست جهت درست خودش رو می‌ده؛ با محافظت کامل در برابر هنگ روی فصل‌های خیلی سنگین
        private static string ApplyTextDirection(string body)
        {
            if (string.IsNullOrEmpty(body) || body.Length > 250000)
            {
                return body;
            }
            chapterIsRtl = DetectDirection(HtmlToPlainText(body)) == 2;
            try
            {
                // اول بلاک‌های داخلی
                body = rxBlockInner.Replace(body, new MatchEvaluator(StampDirection));
                // بعد div‌هایی که بلاک دیگه‌ای داخلشون نیست
                body = rxDivLeaf.Replace(body, new MatchEvaluator(StampDirection));
                // بعد ظرف‌ها
                body = rxContainerBlock.Replace(body, new MatchEvaluator(StampDirection));
            }
            catch (RegexMatchTimeoutException)
            {
            }
            return body;
        }

        private static void ApplyTitleDirection(TextBlock tb, string text)
        {
            tb.FlowDirection = IsLatinText(text) ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        }

        // ---- تایپ توی کادر جستجوی فونت وقتی موس روی لیست بازشده است ----
        private void FocusFontSearchAndInsert(string text)
        {
            txtFontSearch.Focus();
            txtFontSearch.CaretIndex = txtFontSearch.Text.Length;
            txtFontSearch.SelectedText = text;
            txtFontSearch.CaretIndex = txtFontSearch.Text.Length;
        }

        private void cmbFontFamily_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (txtFontSearch.IsKeyboardFocused || string.IsNullOrEmpty(e.Text))
            {
                return;
            }
            FocusFontSearchAndInsert(e.Text);
            e.Handled = true;
        }

        private void cmbFontFamily_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (txtFontSearch.IsKeyboardFocused)
            {
                return;
            }
            if (e.Key == Key.Space)
            {
                FocusFontSearchAndInsert(" ");
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                txtFontSearch.Focus();
                if (txtFontSearch.Text.Length > 0)
                {
                    txtFontSearch.Text = txtFontSearch.Text.Substring(0, txtFontSearch.Text.Length - 1);
                }
                txtFontSearch.CaretIndex = txtFontSearch.Text.Length;
                e.Handled = true;
            }
        }

        // بیشینه‌ی عرض متن (پیکسل) وقتی پنجره بزرگ شده
        private const int MaximizedTextWidth = 1000;

        private string BuildSpacingCss()
        {
            System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
            string css = "body{line-height:" + lineHeight.ToString("0.0", inv) + " !important;padding:16px " + sideMargin.ToString(inv) + "px !important;}body *{line-height:inherit !important;}";
            if (paragraphSpacing > 0)
            {
                css += "p{margin-top:0 !important;margin-bottom:" + paragraphSpacing.ToString("0.0", inv) + "em !important;}";
            }
            // پنجره‌ی بزرگ/تمام‌صفحه: عرض متن محدود و وسط‌چین می‌شه تا خط‌ها زیادی کشیده نشن
            if (WindowState == WindowState.Maximized)
            {
                css += "body{max-width:" + MaximizedTextWidth + "px !important;margin-left:auto !important;margin-right:auto !important;}";
            }
            return css;
        }

        private void ApplySpacingLive()
        {
            if (currentBook == null)
            {
                return;
            }
            string css = BuildSpacingCss().Replace("\\", "\\\\").Replace("'", "\\'");
            string js = "(function(){var s=document.getElementById('readerSpacing');if(!s){return 'no';}if(s.styleSheet){s.styleSheet.cssText='" + css + "';}else{s.innerHTML='" + css + "';}return 'ok';})();";
            RunScriptAsync(js);
        }

        private void btnSpacing_Click(object sender, RoutedEventArgs e)
        {
            // اگه همین الان با کلیک روی دکمه بسته شده، دوباره باز نکن
            if ((DateTime.UtcNow - spacingPopupClosedAt).TotalMilliseconds > 250)
            {
                popupSpacing.IsOpen = true;
            }
        }

        private void popupSpacing_Closed(object sender, EventArgs e)
        {
            spacingPopupClosedAt = DateTime.UtcNow;
            SaveSpacingSettings();
        }

        private void Spacing_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (isLoadingSpacing)
            {
                return;
            }
            lineHeight = sldLineHeight.Value;
            sideMargin = (int)Math.Round(sldSideMargin.Value);
            paragraphSpacing = sldParagraph.Value;
            UpdateSpacingLabels();
            ApplySpacingLive();
        }

        private void btnSpacingReset_Click(object sender, RoutedEventArgs e)
        {
            isLoadingSpacing = true;
            sldLineHeight.Value = 1.8;
            sldSideMargin.Value = 24;
            sldParagraph.Value = 0;
            isLoadingSpacing = false;
            lineHeight = 1.8;
            sideMargin = 24;
            paragraphSpacing = 0;
            UpdateSpacingLabels();
            ApplySpacingLive();
            SaveSpacingSettings();
        }

        private async void ReloadCurrentChapterWithNewStyle()
        {
            if (pdfSource != null)
            {
                ReaderTheme pt = GetCurrentTheme();
                RunScriptAsync("window.__pdfTheme&&window.__pdfTheme('" + pt.Bg + "','" + pt.Text + "'," + (pt.IsDark ? "1" : "0") + "," + (IsPdfLookPicked() ? "1" : "0") + ");");
                return;
            }
            if (currentBook == null || listBoxChapters.SelectedIndex < 0)
            {
                return;
            }
            ReaderTheme theme = GetCurrentTheme();
            string bgColor = theme.Bg;
            string textColor = theme.Text;
            // اگه فونت عوض شده و فونت شخصی/پیشنهادیه، فایل فونت هم داخل صفحه تعریف می‌شه
            string fontFaceJs = "";
            if (!string.Equals(pageFontFamily, currentFontFamily, StringComparison.OrdinalIgnoreCase))
            {
                pageFontFamily = currentFontFamily;
                fontFaceJs = "var fs=document.getElementById('rdrFontFace');if(fs){fs.textContent='" + EscapeForJs(BuildFontFaceCss(currentFontFamily)) + "';}";
            }
            string js = "(function(){var d=document.documentElement,b=document.body;" + fontFaceJs
                + "var st=Math.max(d.scrollTop||0,b.scrollTop||0);var sh=Math.max(d.scrollHeight||0,b.scrollHeight||0);var r=sh>0?st/sh:0;"
                + "b.style.fontFamily=\"'" + currentFontFamily + "',Tahoma,sans-serif\";b.style.fontSize='" + currentFontSize + "px';"
                + "b.style.color='" + textColor + "';b.style.backgroundColor='" + bgColor + "';d.style.backgroundColor='" + bgColor + "';"
                + "var nh=Math.max(d.scrollHeight||0,b.scrollHeight||0);var ns=Math.round(r*nh);d.scrollTop=ns;b.scrollTop=ns;return 'ok';})();";
            string result = await RunScriptAsync(js);
            if (result == null || result == "null")
            {
                // صفحه هنوز آماده نیست یا خطا داد: بخش دوباره بارگذاری می‌شه
                if (currentBook != null && listBoxChapters.SelectedIndex >= 0 && listBoxChapters.SelectedIndex < currentBook.Chapters.Count)
                {
                    ChapterItem chapter = currentBook.Chapters[listBoxChapters.SelectedIndex];
                    LoadChapterContent(chapter.FilePath);
                }
            }
        }

        // ---- نوار اسکرول سفارشی (نوار خود IE مخفی شده) ----
        private double sbTop;

        private double sbHeight;

        private double sbClient;

        private bool sbDragging;

        private double sbDragOffset;

        public void OnScrollInfo(int top, int height, int client)
        {
            sbTop = top;
            sbHeight = height;
            sbClient = client;
            AutoHideOnScroll(top);
            UpdateBookPage();
            SchedulePosSave();
            if (!sbDragging)
            {
                UpdateScrollThumb();
            }
        }

        // شماره‌ی صفحه‌ی کل کتاب (EPUB): صفحه‌ی مجازی ~۱۸۰۰ نویسه‌ای از روی طول متن بخش‌ها؛ برای هر قالب غیر-EPUB خود نمایشگرشون شماره‌ی صفحه می‌دن
        private int[] bookCharCum;          // مجموع تجمعی نویسه‌ها تا پایان هر بخش
        private string bookCharCumFor;
        private const int CharsPerBookPage = 1800;

        private void EnsureBookWeights()
        {
            if (currentBook == null || pdfSource != null || docKind != null || comicMode)
            {
                return;
            }
            string key = currentBook.ExtractPath ?? "";
            if (bookCharCumFor == key && bookCharCum != null)
            {
                return;
            }
            bookCharCumFor = key;
            bookCharCum = null;
            List<string> files = new List<string>();
            foreach (ChapterItem ch in currentBook.Chapters)
            {
                files.Add(ch.FilePath);
            }
            Task.Run(() =>
            {
                int[] cum = new int[files.Count];
                long run = 0;
                Regex tags = new Regex("<[^>]*>", RegexOptions.Compiled);
                for (int i = 0; i < files.Count; i++)
                {
                    try
                    {
                        string html = File.ReadAllText(files[i], Encoding.UTF8);
                        html = Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                        run += tags.Replace(html, "").Trim().Length + 800 * Regex.Matches(html, "<img", RegexOptions.IgnoreCase).Count;
                    }
                    catch
                    {
                    }
                    cum[i] = (int)Math.Min(int.MaxValue, run);
                }
                return cum;
            }).ContinueWith(t =>
            {
                if (t.IsFaulted || bookCharCumFor != key)
                {
                    return;
                }
                bookCharCum = t.Result;
                UpdateBookPage();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void UpdateBookPage()
        {
            if (currentBook == null || pdfSource != null || docKind != null || comicMode)
            {
                return;
            }
            int idx = listBoxChapters.SelectedIndex;
            int n = listBoxChapters.Items.Count;
            if (idx < 0 || n == 0)
            {
                return;
            }
            string chapterText = Loc.F("{0} از {1}", idx + 1, n);
            EnsureBookWeights();
            int[] cum = bookCharCum;
            if (cum == null || cum.Length != n || cum[n - 1] <= 0)
            {
                return;
            }
            long before = idx > 0 ? cum[idx - 1] : 0;
            long len = cum[idx] - before;
            double frac = (sbHeight - sbClient) > 1 ? Math.Max(0.0, Math.Min(1.0, (double)sbTop / (sbHeight - sbClient))) : 0.0;
            int total = Math.Max(1, (int)Math.Ceiling(cum[n - 1] / (double)CharsPerBookPage));
            int page = Math.Max(1, Math.Min(total, (int)((before + len * frac) / CharsPerBookPage) + 1));
            string posText = chapterText + "  ·  " + Loc.F("صفحه {0} از {1}", page, total);
            if (txtChapterPosition.Text != posText)
            {
                txtChapterPosition.Text = posText;
            }
        }

        private void UpdateScrollThumb()
        {
            double trackH = sbTrack.ActualHeight;
            if (sbClient <= 0 || sbHeight <= sbClient + 1 || trackH <= 0)
            {
                sbThumb.Visibility = Visibility.Collapsed;
                return;
            }
            double thumbH = Math.Max(36.0, trackH * sbClient / sbHeight);
            if (thumbH > trackH)
            {
                thumbH = trackH;
            }
            double maxTop = trackH - thumbH;
            double ratio = sbTop / (sbHeight - sbClient);
            if (ratio < 0.0)
            {
                ratio = 0.0;
            }
            if (ratio > 1.0)
            {
                ratio = 1.0;
            }
            sbThumb.Height = thumbH;
            sbThumb.Margin = new Thickness(0.0, maxTop * ratio, 0.0, 0.0);
            sbThumb.Visibility = Visibility.Visible;
        }

        private void SetPageScrollTop(double value)
        {
            if (value < 0.0)
            {
                value = 0.0;
            }
            string v = Math.Round(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            RunScriptAsync("(function(){document.documentElement.scrollTop=" + v + ";document.body.scrollTop=" + v + ";})();");
        }

        private void sbTrack_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateScrollThumb();
        }

        private void sbTrack_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sbThumb.Visibility != Visibility.Visible)
            {
                return;
            }
            Point p = e.GetPosition(sbTrack);
            double thumbTop = sbThumb.Margin.Top;
            if (p.Y >= thumbTop && p.Y <= thumbTop + sbThumb.Height)
            {
                sbDragging = true;
                sbDragOffset = p.Y - thumbTop;
                sbTrack.CaptureMouse();
            }
            else
            {
                SetPageScrollTop(p.Y < thumbTop ? sbTop - sbClient * 0.9 : sbTop + sbClient * 0.9);
            }
            e.Handled = true;
        }

        private void sbTrack_MouseMove(object sender, MouseEventArgs e)
        {
            if (!sbDragging)
            {
                return;
            }
            double maxTop = sbTrack.ActualHeight - sbThumb.Height;
            if (maxTop <= 0.0)
            {
                return;
            }
            Point p = e.GetPosition(sbTrack);
            double newTop = p.Y - sbDragOffset;
            if (newTop < 0.0)
            {
                newTop = 0.0;
            }
            if (newTop > maxTop)
            {
                newTop = maxTop;
            }
            sbThumb.Margin = new Thickness(0.0, newTop, 0.0, 0.0);
            SetPageScrollTop(newTop / maxTop * (sbHeight - sbClient));
        }

        private void sbTrack_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sbDragging)
            {
                sbTrack.ReleaseMouseCapture();
            }
        }

        private void sbTrack_LostMouseCapture(object sender, MouseEventArgs e)
        {
            sbDragging = false;
            UpdateScrollThumb();
        }

        private void sbTrack_MouseEnter(object sender, MouseEventArgs e)
        {
            sbThumb.Opacity = 1.0;
        }

        private void sbTrack_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!sbDragging)
            {
                sbThumb.Opacity = 0.75;
            }
        }

        private void UpdateDarkModeButton()
        {
            ReaderTheme theme = GetCurrentTheme();
            ReaderCard.Background = HexBrush(theme.Bg);
            sbThumb.Background = HexBrush(theme.ScrollThumb);
            Brush accent = (Brush)FindResource("AccentColor");
            Brush idle = HexBrush("#4C4766");
            foreach (UIElement child in ThemePanel.Children)
            {
                System.Windows.Shapes.Ellipse dot = child as System.Windows.Shapes.Ellipse;
                if (dot == null)
                {
                    continue;
                }
                bool selected = (dot.Tag as string) == theme.Key;
                dot.Stroke = (selected ? accent : idle);
                dot.StrokeThickness = (selected ? 3.0 : 1.5);
            }
        }

        private void btnFullScreen_Click(object sender, RoutedEventArgs e)
        {
            ToggleFullScreen();
        }

        private void ToggleFullScreen()
        {
            isFullScreen = !isFullScreen;
            barsHidden = false;
            if (isFullScreen)
            {
                previousWindowState = WindowState;
                savedReaderEffect = ReaderCard.Effect;
                TitleRow.Height = new GridLength(0.0);
                TitleBar.Visibility = Visibility.Collapsed;
                SidebarColumn.Width = new GridLength(0.0);
                SidebarBorder.Visibility = Visibility.Collapsed;
                TopBar.Visibility = Visibility.Collapsed;
                BottomBar.Visibility = Visibility.Collapsed;
                ContentGrid.Margin = new Thickness(0.0);
                ReaderCard.CornerRadius = new CornerRadius(0.0);
                ReaderCard.BorderThickness = new Thickness(0.0);
                ReaderCard.Padding = new Thickness(0.0);
                ReaderCard.Effect = null;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                TitleRow.Height = new GridLength(52.0);
                TitleBar.Visibility = Visibility.Visible;
                SidebarColumn.Width = new GridLength(280.0);
                SidebarBorder.Visibility = Visibility.Visible;
                TopBar.Visibility = Visibility.Visible;
                BottomBar.Visibility = Visibility.Visible;
                ContentGrid.Margin = new Thickness(28.0, 20.0, 28.0, 18.0);
                ReaderCard.CornerRadius = new CornerRadius(18.0);
                ReaderCard.BorderThickness = new Thickness(1.0);
                ReaderCard.Padding = new Thickness(6.0);
                ReaderCard.Effect = savedReaderEffect;
                ResizeMode = ResizeMode.CanResizeWithGrip;
                WindowMax.SetState(this, WindowState.Normal);
                WindowMax.SetState(this, previousWindowState);
            }
            txtFullScreen.Text = Loc.T(isFullScreen ? "خروج از تمام صفحه" : "تمام صفحه");
            icoFullScreen.Data = (Geometry)FindResource(isFullScreen ? "IcoExitFullscreen" : "IcoFullscreen");
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullScreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && isFullScreen)
            {
                ToggleFullScreen();
                e.Handled = true;
            }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && !(Keyboard.FocusedElement is TextBox))
            {
                OpenBookSearch();
                e.Handled = true;
            }
            else
            {
                string id = ShortcutService.Resolve(e, "rd.");
                if (id != null)
                {
                    ModifierKeys mods = Keyboard.Modifiers;
                    bool typing = Keyboard.FocusedElement is TextBox;
                    if (typing && (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
                    {
                        return;
                    }
                    e.Handled = true;
                    RunReaderAction(id);
                }
            }
        }

        // Ctrl+F وقتی فوکوس بیرون از صفحه‌ی کتاب باشه (مثلاً روی فهرست بخش‌ها)
        private void OpenBookSearch()
        {
            try
            {
                webBrowser1.Focus();
                RunScriptAsync("if(window.__fndOpen){window.__fndOpen();}else if(window.__pdfSearch){window.__pdfSearch();}");
            }
            catch
            {
            }
        }

        private void btnBookSearch_Click(object sender, RoutedEventArgs e)
        {
            OpenBookSearch();
        }

        private void OnQuoteSaved(string text)
        {
            if (currentLibraryBook == null)
            {
                return;
            }
            string chapter = pdfSource != null ? "" : (txtChapterTitle.Text ?? "");
            bool added = QuoteStore.Add(currentLibraryBook.Id, chapter, text);
            ShowNotice(Loc.T(added ? "نقل‌قول ذخیره شد" : "این نقل‌قول از قبل ذخیره بود"));
        }

        private void ShowNotice(string text)
        {
            try
            {
                txtFontNotice.Text = text;
                if (fontNoticeTimer == null)
                {
                    fontNoticeTimer = new DispatcherTimer();
                    fontNoticeTimer.Tick += (object s, EventArgs e) =>
                    {
                        fontNoticeTimer.Stop();
                        txtFontNotice.Text = "";
                    };
                }
                fontNoticeTimer.Stop();
                fontNoticeTimer.Interval = TimeSpan.FromSeconds(2.5);
                fontNoticeTimer.Start();
            }
            catch
            {
            }
        }

        private string ChapterTitleOf(int idx)
        {
            if (currentBook != null && idx >= 0 && idx < currentBook.Chapters.Count)
            {
                return currentBook.Chapters[idx].Title ?? "";
            }
            return "";
        }

        // کلید B توی صفحه: نشانک دقیق همین جا (اگه از قبل نشانکی همین‌جاست، برداشته می‌شه)
        private void OnBookmarkRequest(int idx, int off, string snippet)
        {
            bool added = MarkStore.ToggleBookmark(currentLibraryBook.Id, idx, off, snippet, ChapterTitleOf(idx));
            ShowNotice(Loc.T(added ? "نشانک گذاشته شد" : "نشانک برداشته شد"));
        }

        private void OnHighlightAdded(string id, int idx, int s, int e, string color, string text)
        {
            MarkStore.AddHighlight(currentLibraryBook.Id, new HighlightItem
            {
                Id = id,
                Idx = idx,
                S = s,
                E = e,
                Color = color,
                Text = text,
                Chapter = ChapterTitleOf(idx),
                Date = DateTime.Now.ToString("yyyy-MM-dd")
            });
        }

        private int pendingMarkIdx = -1;

        private int pendingMarkOff;

        // رفتن دقیق به یک نشانک/هایلایت: اگه بخشش توی صفحه نیست اول بخش باز می‌شه
        private void GoToMark(int idx, int off)
        {
            if (currentBook == null || pdfSource != null || idx < 0 || idx >= currentBook.Chapters.Count)
            {
                return;
            }
            if (idx >= contFirst && idx <= contLast)
            {
                RunScriptAsync("window.__mkGo&&window.__mkGo(" + idx + "," + off + ");");
                return;
            }
            pendingMarkIdx = idx;
            pendingMarkOff = off;
            if (listBoxChapters.SelectedIndex == idx)
            {
                listBoxChapters.SelectedIndex = -1;
            }
            listBoxChapters.SelectedIndex = idx;
        }

        private async void RunPendingMark()
        {
            int idx = pendingMarkIdx;
            int off = pendingMarkOff;
            pendingMarkIdx = -1;
            if (idx < 0 || windowClosed)
            {
                return;
            }
            try
            {
                await Task.Delay(150);
                if (!windowClosed)
                {
                    await RunScriptAsync("window.__mkGo&&window.__mkGo(" + idx + "," + off + ");");
                }
            }
            catch
            {
            }
        }

        private void btnMarks_Click(object sender, RoutedEventArgs e)
        {
            if (currentLibraryBook == null || pdfSource != null)
            {
                return;
            }
            MarksWindow.ShowFor(this, currentLibraryBook.Id, currentLibraryBook.Title,
                (int i, int o) => GoToMark(i, o),
                () => { RunScriptAsync("window.__hlReload&&window.__hlReload(" + MarkStore.HighlightsJs(currentLibraryBook.Id) + ");"); });
        }

        // ---- مخفی شدن خودکار نوارها هنگام مطالعه (EPUB) ----
        private bool autoHideBars = AppSettings.Get("AutoHideBars", "0") == "1";

        private bool barsHidden;

        private double barScrollAnchor;

        private DispatcherTimer barsNoZTimer;

        private void ApplyAutoHideButton()
        {
            btnAutoHide.Background = (Brush)FindResource(autoHideBars ? "AccentColorDark" : "HoverColor");
            btnAutoHide.Foreground = autoHideBars ? Brushes.White : ((Brush)FindResource("TextMuted"));
        }

        private void btnAutoHide_Click(object sender, RoutedEventArgs e)
        {
            autoHideBars = !autoHideBars;
            AppSettings.Set("AutoHideBars", autoHideBars ? "1" : "0");
            AppSettings.Save();
            ApplyAutoHideButton();
            if (!autoHideBars && barsHidden)
            {
                SetBarsHidden(false);
            }
            ShowNotice(Loc.T(autoHideBars ? "نوارها موقع خوندن خودکار پنهان می‌شن" : "پنهان‌شدن خودکار نوارها خاموش شد"));
        }

        private void SetBarsHidden(bool hide)
        {
            if (barsHidden == hide)
            {
                return;
            }
            barsHidden = hide;
            // موقع عوض شدن ارتفاع صفحه، متن جابه‌جا نشه (صفحه‌ی کتاب موقتاً تنظیم خودکار نسبت اسکرول رو ندیده می‌گیره)
            RunScriptAsync("window.__rdrNoZ=true;");
            TopBar.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            BottomBar.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            barScrollAnchor = sbTop;
            if (barsNoZTimer == null)
            {
                barsNoZTimer = new DispatcherTimer();
                barsNoZTimer.Interval = TimeSpan.FromMilliseconds(600);
                barsNoZTimer.Tick += (object s, EventArgs ev) =>
                {
                    barsNoZTimer.Stop();
                    if (!windowClosed)
                    {
                        RunScriptAsync("window.__rdrNoZ=false;");
                    }
                };
            }
            barsNoZTimer.Stop();
            barsNoZTimer.Start();
        }

        private void AutoHideOnScroll(int top)
        {
            if (!autoHideBars || isFullScreen || pdfSource != null)
            {
                return;
            }
            if (!barsHidden)
            {
                if (top < barScrollAnchor)
                {
                    barScrollAnchor = top;
                }
                else if (top - barScrollAnchor > 90 && top > 140 && !TopBar.IsMouseOver && !BottomBar.IsMouseOver)
                {
                    SetBarsHidden(true);
                }
            }
            else
            {
                if (top > barScrollAnchor)
                {
                    barScrollAnchor = top;
                }
                else if (barScrollAnchor - top > 40 || top <= 60)
                {
                    SetBarsHidden(false);
                }
            }
        }

        private void OnBarsPeek()
        {
            if (barsHidden && autoHideBars && pdfSource == null)
            {
                SetBarsHidden(false);
            }
        }

        private void btnQuotes_Click(object sender, RoutedEventArgs e)
        {
            if (currentLibraryBook == null)
            {
                return;
            }
            QuotesWindow.ShowFor(this, currentLibraryBook.Id, currentLibraryBook.Title);
        }

        private void btnContinuousMode_Click(object sender, RoutedEventArgs e)
        {
            continuousMode = !continuousMode;
            txtContinuous.Text = Loc.T(continuousMode ? "حالت پیوسته: روشن" : "حالت پیوسته: خاموش");
            btnContinuousMode.Background = (Brush)FindResource(continuousMode ? "AccentColorDark" : "HoverColor");
            btnContinuousMode.Foreground = (continuousMode ? Brushes.White : ((Brush)FindResource("TextMuted")));
            if (continuousMode)
            {
                StartScrollWatcher();
            }
            else
            {
                StopScrollWatcher();
            }
        }

        private bool scrollCheckBusy;

        private void StartScrollWatcher()
        {
            if (scrollCheckTimer == null)
            {
                scrollCheckTimer = new DispatcherTimer();
                scrollCheckTimer.Interval = TimeSpan.FromMilliseconds(800.0);
                scrollCheckTimer.Tick += ScrollCheckTimer_Tick;
            }
            scrollCheckTimer.Start();
        }

        private void StopScrollWatcher()
        {
            if (scrollCheckTimer != null)
            {
                scrollCheckTimer.Stop();
            }
        }

        private async void ScrollCheckTimer_Tick(object sender, EventArgs e)
        {
            if (!continuousMode || isAppendingChapter || scrollCheckBusy || currentBook == null || pdfSource != null)
            {
                return;
            }
            scrollCheckBusy = true;
            try
            {
                // آستانه‌ی چسباندن بخش بعد: ۱۲۰۰ پیکسل مانده به ته (هم‌ارز اندروید) تا بخش
                // قبل از رسیدن کاربر به ته صفحه آماده باشد، نه بعد از آن.
                string checkScript = "(function(){if(window.__rdrGen!==" + docGen + ")return 'x';var d=document.documentElement,b=document.body;var st=Math.max(d.scrollTop||0,b.scrollTop||0);var info=window.__rdrGetChaps?window.__rdrGetChaps():null;var sh=info?info.sh:Math.max(d.scrollHeight||0,b.scrollHeight||0);var ch=info?info.ch:(d.clientHeight||window.innerHeight);var idx=-1;if(info){var a=info.a;for(var i=0;i<a.length;i++){if(a[i][0]<=st+ch/3){idx=a[i][1];}}}else{var cs=b.querySelectorAll('.rdr-chap');for(var i=0;i<cs.length;i++){if(cs[i].offsetTop<=st+ch/3){idx=parseInt(cs[i].getAttribute('data-idx'),10);}}}return (((st+ch)>=(sh-1200))?'1':'0')+'|'+((st<=300)?'1':'0')+'|'+idx;})();";
                string text = JsonToString(await RunScriptAsync(checkScript));
                if (string.IsNullOrEmpty(text) || text == "x")
                {
                    return;
                }
                string[] parts = text.Split('|');
                if (parts.Length != 3)
                {
                    return;
                }
                int idx;
                if (int.TryParse(parts[2], out idx))
                {
                    UpdateCurrentChapterFromScroll(idx);
                }
                if (parts[0] == "1")
                {
                    AppendNextChapter();
                }
                else if (parts[1] == "1")
                {
                    PrependPreviousChapter();
                }
            }
            catch
            {
            }
            finally
            {
                scrollCheckBusy = false;
            }
        }

        // بخشی که الان توی صفحه دیده می‌شه رو توی لیست، عنوان و پیشرفت ذخیره‌شده هماهنگ می‌کنه
        private void UpdateCurrentChapterFromScroll(int idx)
        {
            if (currentBook == null || idx < contFirst || idx > contLast)
            {
                return;
            }
            if (idx < 0 || idx >= currentBook.Chapters.Count || idx == listBoxChapters.SelectedIndex)
            {
                return;
            }
            ChapterItem chapter = currentBook.Chapters[idx];
            isProgrammaticSelection = true;
            try
            {
                listBoxChapters.SelectedIndex = idx;
                listBoxChapters.ScrollIntoView(listBoxChapters.SelectedItem);
            }
            finally
            {
                isProgrammaticSelection = false;
            }
            txtChapterTitle.Text = chapter.Title;
                txtChapterTitle.FlowDirection = Loc.Flow;
                Loc.FixTextDirection(txtChapterTitle);
                ApplyTitleDirection(txtChapterTitle, chapter.Title ?? "");
            txtChapterPosition.Text = Loc.F("{0} از {1}", idx + 1, listBoxChapters.Items.Count);
            SaveReadingProgress(idx);
        }

        private string BuildChapterDivider(string title)
        {
            string dividerBorderColor = GetCurrentTheme().Divider;
            return "<div style='margin:40px 0 24px 0;padding-top:20px;border-top:2px solid " + dividerBorderColor + ";text-align:center;color:" + (GetCurrentTheme().Key.StartsWith("rz.") ? GetCurrentTheme().ScrollThumb : "#A78BFA") + ";font-weight:bold;font-size:16px;'>" + WebUtility.HtmlEncode(title) + "</div>";
        }


        // هم خوندن فایل و هم آماده‌سازی HTML روی نخ پس‌زمینه انجام می‌شه تا موقع اسکرول هیچ لگی نیفته
        private async Task<string> ReadChapterBodyAsync(ChapterItem chapter)
        {
            string path = chapter.FilePath;
            string folder = Path.GetDirectoryName(path);
            return await Task.Run(() =>
            {
                string html;
                using (StreamReader reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    html = reader.ReadToEnd();
                }
                bool isLtr;
                return PrepareChapterBodyStatic(html, folder, out isLtr);
            });
        }

        private async void AppendNextChapter()
        {
            if (currentBook == null)
            {
                return;
            }
            if (isAppendingChapter)
            {
                return;
            }
            int nextIndex = contLast + 1;
            if (nextIndex >= currentBook.Chapters.Count)
            {
                return;
            }
            isAppendingChapter = true;
            try
            {
                ChapterItem nextChapter = currentBook.Chapters[nextIndex];
                string bodyContent = await ReadChapterBodyAsync(nextChapter);
                string chunk = "<div class=\"rdr-chap\" data-idx=\"" + nextIndex + "\"" + ChapterDirAttr(bodyContent) + ">" + BuildChapterDivider(nextChapter.Title) + bodyContent + "</div>";
                string jsAppend = "(function(){if(window.__rdrGen!==" + docGen + ")return 0;document.body.insertAdjacentHTML('beforeend', '" + EscapeForJs(chunk) + "');return 1;})();";
                string result = await RunScriptAsync(jsAppend);
                if (result == "1")
                {
                    contLast = nextIndex;
                }
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در بارگذاری بخش بعدی:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            finally
            {
                isAppendingChapter = false;
            }
        }

        // بخش قبلی رو بالای صفحه اضافه می‌کنه و جای اسکرول رو طوری تنظیم می‌کنه که متن نپره
        private async void PrependPreviousChapter()
        {
            if (currentBook == null)
            {
                return;
            }
            if (isAppendingChapter)
            {
                return;
            }
            int prevIndex = contFirst - 1;
            if (prevIndex < 0 || contFirst >= currentBook.Chapters.Count)
            {
                return;
            }
            isAppendingChapter = true;
            try
            {
                ChapterItem prevChapter = currentBook.Chapters[prevIndex];
                ChapterItem followingChapter = currentBook.Chapters[contFirst];
                string bodyContent = await ReadChapterBodyAsync(prevChapter);
                string chunk = "<div class=\"rdr-chap\" data-idx=\"" + prevIndex + "\"" + ChapterDirAttr(bodyContent) + ">" + bodyContent + "</div>";
                string divider = BuildChapterDivider(followingChapter.Title);
                string js = "(function(){if(window.__rdrGen!==" + docGen + ")return 0;"
                    + "var d=document.documentElement,b=document.body;"
                    + "function H(){return Math.max(d.scrollHeight||0,b.scrollHeight||0);}"
                    + "function T(){return Math.max(d.scrollTop||0,b.scrollTop||0);}"
                    + "function S(v){d.scrollTop=v;b.scrollTop=v;}"
                    + "var cs=b.getElementsByTagName('div'),f=null;"
                    + "for(var i=0;i<cs.length;i++){if(cs[i].className=='rdr-chap'){f=cs[i];break;}}"
                    + "var oh=H(),ot=T();"
                    + "if(f){f.insertAdjacentHTML('afterbegin','" + EscapeForJs(divider) + "');}"
                    + "b.insertAdjacentHTML('afterbegin','" + EscapeForJs(chunk) + "');"
                    + "var ph=H();S(ot+(ph-oh));"
                    + "var until=new Date().getTime()+3000;"
                    + "var c=null;cs=b.getElementsByTagName('div');"
                    + "for(var j=0;j<cs.length;j++){if(cs[j].className=='rdr-chap'){c=cs[j];break;}}"
                    + "if(c){var im=c.getElementsByTagName('img');"
                    + "for(var k=0;k<im.length;k++){if(!im[k].complete){im[k].onload=function(){if(new Date().getTime()>until)return;var h2=H(),df=h2-ph;ph=h2;if(df!==0){S(T()+df);}};}}}"
                    + "return 1;})();";
                string result = await RunScriptAsync(js);
                if (result == "1")
                {
                    contFirst = prevIndex;
                }
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در بارگذاری بخش قبلی:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            finally
            {
                isAppendingChapter = false;
            }
        }

        // ================= نمایشگر کتاب (WebView2) =================

        private bool webViewInitStarted = false;

        private bool navAllowed = false;

        // اگه کتاب باز‌شده در اصل PDF باشه، مسیر PDF اصلی که با نمایشگر خود PDF نشون داده می‌شه
        private string pdfSource;
        private bool comicMode;
        private bool comicNative;
        private string docKind;

        private bool pdfShown;

        private string pagesFolder;

        private string currentPageFile;

        private readonly List<string> stalePageFiles = new List<string>();

        private static readonly Dictionary<string, string> recommendedFamilyCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> fontFaceCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private void InitWebViewHooks()
        {
            Loaded += (object s, RoutedEventArgs e) =>
            {
                if ((currentPageFile != null || pdfSource != null) && webBrowser1.CoreWebView2 == null)
                {
                    StartWebViewInit();
                }
            };
            // اگه کلیدهای میانبر توی پنجره‌ی دیگه عوض شده باشن، به صفحه‌ی کتاب هم خبر داده می‌شه
            Activated += (object s, EventArgs e) => PushShortcutsToPage();
        }

        // متن بخش رو توی یک فایل موقت می‌نویسه و نمایشگر رو بهش می‌بره
        // (تا عکس‌های داخل کتاب با آدرس فایل درست دیده بشن و محدودیت حجم هم نداشته باشیم)
        private void ShowHtmlPage(string html)
        {
            if (windowClosed)
            {
                return;
            }
            try
            {
                if (pdfSource != null)
                {
                    if (pdfShown && webBrowser1.CoreWebView2 != null)
                    {
                        return;
                    }
                    pdfShown = true;
                    if (webBrowser1.CoreWebView2 != null)
                    {
                        NavigateToCurrentPage();
                    }
                    else
                    {
                        webBrowser1.Visibility = Visibility.Hidden;
                        StartWebViewInit();
                    }
                    return;
                }
                if (pagesFolder == null)
                {
                    pagesFolder = Path.Combine(Path.GetTempPath(), "EpubReaderApp_pages", Guid.NewGuid().ToString("N"));
                }
                Directory.CreateDirectory(pagesFolder);
                string file = Path.Combine(pagesFolder, "page_" + docGen + ".html");
                File.WriteAllText(file, html, new UTF8Encoding(false));
                if (currentPageFile != null && !string.Equals(currentPageFile, file, StringComparison.OrdinalIgnoreCase))
                {
                    stalePageFiles.Add(currentPageFile);
                }
                currentPageFile = file;
                if (webBrowser1.CoreWebView2 != null)
                {
                    NavigateToCurrentPage();
                }
                else
                {
                    // تا اولین صفحه آماده نشده، نمایشگر مخفی می‌مونه که سفیدی بیخودی دیده نشه
                    webBrowser1.Visibility = Visibility.Hidden;
                    StartWebViewInit();
                }
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در نمایش بخش:\n") + ex.Message, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
            }
        }

        private void NavigateToCurrentPage()
        {
            if (webBrowser1.CoreWebView2 == null || (currentPageFile == null && pdfSource == null))
            {
                return;
            }
            if (pdfSource != null)
            {
                try
                {
                    ReaderTheme pdfTheme = GetCurrentTheme();
                    int startPage = (currentLibraryBook != null && currentLibraryBook.TotalChapters > 1) ? currentLibraryBook.LastChapterIndex + 1 : 1;
                    if (docKind != null)
                    {
                        PdfViewerHost.AttachComic(webBrowser1.CoreWebView2, currentBook.ExtractPath);
                        navAllowed = true;
                        webBrowser1.CoreWebView2.Navigate(PdfViewerHost.BuildDocUrl(docKind, currentBook.ExtractPath, currentBook.Chapters, currentLibraryBook != null ? currentLibraryBook.Id : "", pdfTheme.Bg, pdfTheme.Text, pdfTheme.IsDark, startPage, ReadPdfZoom()));
                        return;
                    }
                    if (comicMode && comicNative)
                    {
                        if (currentBook.NativePages == null || currentBook.NativePages.Count == 0)
                        {
                            throw new InvalidDataException(Loc.T("صفحه‌ای پیدا نشد"));
                        }
                        if (!string.IsNullOrEmpty(currentBook.NativeZipPath) && currentBook.NativeZipEntries != null)
                        {
                            PdfViewerHost.AttachComicZip(webBrowser1.CoreWebView2, currentBook.NativeZipPath, currentBook.NativeZipEntries);
                            navAllowed = true;
                            webBrowser1.CoreWebView2.Navigate(PdfViewerHost.BuildComicUrl(currentBook.NativePages, currentBook.NativeStarts ?? new List<KeyValuePair<string, int>>(), currentLibraryBook != null ? currentLibraryBook.Id : "", pdfTheme.Bg, pdfTheme.Text, pdfTheme.IsDark, startPage, ReadPdfZoom(), null) + PdfOffParam(startPage));
                        }
                        else
                        {
                            PdfViewerHost.AttachComic(webBrowser1.CoreWebView2, currentBook.ExtractPath);
                            navAllowed = true;
                            webBrowser1.CoreWebView2.Navigate(PdfViewerHost.BuildComicUrl(currentBook.NativePages, currentBook.NativeStarts ?? new List<KeyValuePair<string, int>>(), currentLibraryBook != null ? currentLibraryBook.Id : "", pdfTheme.Bg, pdfTheme.Text, pdfTheme.IsDark, startPage, ReadPdfZoom(), currentBook.ExtractPath) + PdfOffParam(startPage));
                        }
                        return;
                    }
                    if (comicMode)
                    {
                        List<KeyValuePair<string, int>> comicStarts;
                        List<string> comicPages = PdfViewerHost.CollectComicPages(currentBook.ExtractPath, currentBook.Chapters, out comicStarts);
                        if (comicPages.Count == 0)
                        {
                            throw new InvalidDataException(Loc.T("صفحه‌ای پیدا نشد"));
                        }
                        PdfViewerHost.AttachComic(webBrowser1.CoreWebView2, currentBook.ExtractPath);
                        navAllowed = true;
                        webBrowser1.CoreWebView2.Navigate(PdfViewerHost.BuildComicUrl(comicPages, comicStarts, currentLibraryBook != null ? currentLibraryBook.Id : "", pdfTheme.Bg, pdfTheme.Text, pdfTheme.IsDark, startPage, ReadPdfZoom(), currentBook.ExtractPath) + PdfOffParam(startPage));
                        return;
                    }
                    PdfViewerHost.Attach(webBrowser1.CoreWebView2, pdfSource);
                    navAllowed = true;
                    webBrowser1.CoreWebView2.Navigate(PdfViewerHost.BuildUrl(pdfSource, pdfTheme.Bg, pdfTheme.Text, pdfTheme.IsDark, startPage, ReadPdfZoom(), currentLibraryBook != null && (string.IsNullOrEmpty(currentLibraryBook.CoverImagePath) || !File.Exists(currentLibraryBook.CoverImagePath)), IsPdfLookPicked()) + PdfOffParam(startPage));
                }
                catch (Exception ex)
                {
                    navAllowed = false;
                    LibraryService.LogOpen("[Reader] PDF viewer failed: " + ex);
                    DarkMessageBox.Show(Loc.T("نمایشگر PDF شروع نشد.") + "\n" + ex.Message, Loc.T("نمایشگر کتاب"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }
            navAllowed = true;
            webBrowser1.CoreWebView2.Navigate(new Uri(currentPageFile).AbsoluteUri);
        }

        // محیط WebView2 فقط یک‌بار ساخته می‌شه و بین کتابخونه (گرم‌کردن) و پنجره‌ی خوانش مشترکه
        private static Task<CoreWebView2Environment> webViewEnvTask;

        public static Task<CoreWebView2Environment> GetWebViewEnvironmentAsync()
        {
            if (webViewEnvTask == null || webViewEnvTask.IsFaulted || webViewEnvTask.IsCanceled)
            {
                string dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EpubReaderApp", "WebView2");
                Directory.CreateDirectory(dataFolder);
                webViewEnvTask = CoreWebView2Environment.CreateAsync(null, dataFolder);
            }
            return webViewEnvTask;
        }

        private async void StartWebViewInit()
        {
            if (webViewInitStarted || !IsLoaded)
            {
                return;
            }
            webViewInitStarted = true;
            try
            {
                CoreWebView2Environment env = await GetWebViewEnvironmentAsync();
                await webBrowser1.EnsureCoreWebView2Async(env);

                CoreWebView2 core = webBrowser1.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.WebMessageReceived += Core_WebMessageReceived;
                core.NavigationStarting += Core_NavigationStarting;
                core.NavigationCompleted += Core_NavigationCompleted;
                core.NewWindowRequested += (object s, CoreWebView2NewWindowRequestedEventArgs e) => { e.Handled = true; };
                core.ProcessFailed += (object s, CoreWebView2ProcessFailedEventArgs e) =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            if (webBrowser1.CoreWebView2 != null)
                            {
                                NavigateToCurrentPage();
                            }
                        }
                        catch
                        {
                        }
                    }));
                };
                NavigateToCurrentPage();
            }
            catch (Exception ex)
            {
                webViewInitStarted = false;
                webBrowser1.Visibility = Visibility.Visible;
                LibraryService.LogOpen("[Reader] WebView2 init failed: " + ex);
                if (!(ex is WebView2RuntimeNotFoundException))
                {
                    // Runtime هست ولی چیز دیگه‌ای خراب شده؛ علت واقعی رو نشون بده
                    DarkMessageBox.Show(
                        Loc.T("نمایشگر کتاب شروع نشد.\n\n") + ex.GetType().Name + ":\n" + ex.Message + Loc.T("\n\n(جزئیات در فایل open.log داخل پوشه‌ی %APPDATA%\\EpubReaderApp ذخیره شد.)"),
                        Loc.T("نمایشگر کتاب"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                MessageBoxResult answer = DarkMessageBox.Show(
                    Loc.T("برای نمایش کتاب، برنامه‌ی «Microsoft Edge WebView2 Runtime» لازم است و روی این سیستم پیدا نشد یا اجرا نشد.\n\nصفحه‌ی دانلود آن باز شود؟"),
                    Loc.T("نمایشگر کتاب"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer == MessageBoxResult.Yes)
                {
                    try
                    {
                        Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
                    }
                    catch
                    {
                    }
                }
            }
        }

        // فقط خود صفحه‌ی بخش اجازه‌ی بارگذاری داره (لینک‌های بیرونی و لینک به فایل‌های دیگه بلاک می‌شن)
        private void Core_NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (navAllowed)
            {
                navAllowed = false;
                return;
            }
            string uri = e.Uri ?? "";
            if (pdfSource != null)
            {
                // فقط خود نمایشگر PDF و فایل همون PDF اجازه‌ی بارگذاری دارن
                if (!PdfViewerHost.IsAllowedUri(uri))
                {
                    e.Cancel = true;
                }
                return;
            }
            int hash = uri.IndexOf('#');
            string withoutHash = (hash >= 0) ? uri.Substring(0, hash) : uri;
            try
            {
                if (currentPageFile != null && string.Equals(withoutHash, new Uri(currentPageFile).AbsoluteUri, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
            catch
            {
            }
            e.Cancel = true;
        }

        private void Core_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (webBrowser1.Visibility != Visibility.Visible)
            {
                webBrowser1.Visibility = Visibility.Visible;
            }
            if (pdfSource != null)
            {
                PushShortcutsToPage();
            }
            else if (pendingMarkIdx >= 0)
            {
                RunPendingMark();
            }
            else if (pendingAnchorIdx >= 0)
            {
                RunPendingAnchor();
            }
            else if (pendingRestoreIdx >= 0)
            {
                RunPendingRestore();
            }
            if (pendingFindQ != null && pdfSource == null)
            {
                RunPendingFind();
            }
            for (int i = stalePageFiles.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (File.Exists(stalePageFiles[i]))
                    {
                        File.Delete(stalePageFiles[i]);
                    }
                    stalePageFiles.RemoveAt(i);
                }
                catch
                {
                }
            }
        }

        private int pendingAnchorIdx = -1;

        private string pendingAnchor = null;

        private static string NormPathKey(string path)
        {
            try
            {
                return Path.GetFullPath(path).Replace('/', '\\').ToLowerInvariant();
            }
            catch
            {
                return (path ?? "").Replace('/', '\\').ToLowerInvariant();
            }
        }

        // کلیک روی لینک داخل کتاب (مثل فهرست مطالب): به همون بخش (و جای لینک) می‌پره
        private void OnBookLink(string url)
        {
            try
            {
                if (currentBook == null || pdfSource != null)
                {
                    return;
                }
                Uri u = new Uri(url);
                if (!u.IsFile)
                {
                    return;
                }
                string target = NormPathKey(u.LocalPath);
                string frag = Uri.UnescapeDataString((u.Fragment ?? "").TrimStart('#'));
                for (int i = 0; i < currentBook.Chapters.Count; i++)
                {
                    string fp = currentBook.Chapters[i].FilePath;
                    if (!string.IsNullOrEmpty(fp) && NormPathKey(fp) == target)
                    {
                        GoToChapterAnchor(i, frag);
                        return;
                    }
                }
            }
            catch
            {
            }
        }

        // پنجره‌ی پاورقی: لینک به فایل دیگه (مثلاً notes.xhtml#fn1) رو پیدا می‌کنه و متنش رو به صفحه می‌فرسته
        private async void OnFootnoteRequest(string url, int x, int y)
        {
            string note = null;
            try
            {
                if (currentBook != null)
                {
                    Uri u = new Uri(url);
                    if (u.IsFile)
                    {
                        string target = NormPathKey(u.LocalPath);
                        string frag = Uri.UnescapeDataString((u.Fragment ?? "").TrimStart('#'));
                        string path = null;
                        for (int i = 0; i < currentBook.Chapters.Count; i++)
                        {
                            string fp = currentBook.Chapters[i].FilePath;
                            if (!string.IsNullOrEmpty(fp) && NormPathKey(fp) == target) { path = fp; break; }
                        }
                        if (path != null && frag.Length > 0)
                        {
                            note = await Task.Run(() =>
                            {
                                try { return ReaderFootnote.ExtractNoteHtml(File.ReadAllText(path, Encoding.UTF8), frag); }
                                catch { return null; }
                            });
                        }
                    }
                }
            }
            catch
            {
                note = null;
            }
            if (note == null)
            {
                OnBookLink(url);
                return;
            }
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(note));
            await RunScriptAsync("window.__rdrNote&&window.__rdrNote('" + b64 + "'," + x + "," + y + ");");
        }

        private void btnFootnote_Click(object sender, RoutedEventArgs e)
        {
            ReaderFootnote.Enabled = !ReaderFootnote.Enabled;
            ApplyFootnoteButton();
            RunScriptAsync("window.__rdrFn=" + (ReaderFootnote.Enabled ? "true" : "false") + ";");
        }

        private void ApplyFootnoteButton()
        {
            bool on = ReaderFootnote.Enabled;
            btnFootnote.Background = (Brush)FindResource(on ? "AccentColorDark" : "HoverColor");
            btnFootnote.Foreground = on ? Brushes.White : ((Brush)FindResource("TextMuted"));
        }

        private void GoToChapterAnchor(int idx, string frag)
        {
            if (currentBook == null || pdfSource != null || idx < 0 || idx >= currentBook.Chapters.Count)
            {
                return;
            }
            if (idx >= contFirst && idx <= contLast && idx == listBoxChapters.SelectedIndex)
            {
                RunScriptAsync("window.__rdrGoAnchor&&window.__rdrGoAnchor(" + idx + ",'" + CssQuote(frag) + "');");
                return;
            }
            pendingAnchorIdx = idx;
            pendingAnchor = frag;
            if (listBoxChapters.SelectedIndex == idx)
            {
                listBoxChapters.SelectedIndex = -1;
            }
            listBoxChapters.SelectedIndex = idx;
        }

        // ----- جستجوی داخل کتاب (EPUB) -----
        private int[] findHits;
        private string findQuery;
        private string pendingFindQ;
        private int pendingFindDir = 1;
        private int pendingFindChap = -1;
        private int pendingFindK = -1;

        private sealed class FindChapterData
        {
            public string Orig;
            public string Norm;
            public int[] Map;
        }

        private readonly Dictionary<int, FindChapterData> findTextCache = new Dictionary<int, FindChapterData>();
        private string findCacheBook;

        private FindChapterData FindChapter(int i)
        {
            FindChapterData data;
            lock (findTextCache)
            {
                if (findTextCache.TryGetValue(i, out data)) { return data; }
            }
            data = new FindChapterData();
            try
            {
                string fp = currentBook.Chapters[i].FilePath;
                string html = File.ReadAllText(fp, Encoding.UTF8);
                data.Orig = ReaderFind.PlainText(html);
                data.Norm = ReaderFind.NormWithMap(data.Orig, out data.Map);
            }
            catch
            {
                data.Orig = "";
                data.Norm = "";
                data.Map = new int[0];
            }
            lock (findTextCache) { findTextCache[i] = data; }
            return data;
        }

        private sealed class FindResult
        {
            public int[] Hits;
            public string ListJson;
        }

        // همه‌ی فصل‌ها رو می‌گرده: تعداد نتیجه‌ی هر فصل + فهرست جمله‌های نتیجه (حداکثر ۳۰۰ تا)
        private Task<FindResult> ComputeFind(string q)
        {
            EpubBook book = currentBook;
            string nq = ReaderFind.Norm(q);
            return Task.Run(() =>
            {
                FindResult res = new FindResult();
                int n = (book != null) ? book.Chapters.Count : 0;
                res.Hits = new int[n];
                StringBuilder list = new StringBuilder("[");
                int shown = 0;
                if (nq.Length > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        FindChapterData d = FindChapter(i);
                        int from = 0;
                        int k = 0;
                        while (true)
                        {
                            int at = d.Norm.IndexOf(nq, from, StringComparison.Ordinal);
                            if (at < 0 || k >= 5000) { break; }
                            if (shown < 300 && k < 40 && at < d.Map.Length)
                            {
                                string sb1, sm, sa;
                                ReaderFind.Snippet(d.Orig, d.Map, at, nq.Length, out sb1, out sm, out sa);
                                if (shown > 0) { list.Append(','); }
                                list.Append("{\"c\":").Append(i).Append(",\"k\":").Append(k)
                                    .Append(",\"t\":").Append(ReaderFind.JsStr(book.Chapters[i].Title))
                                    .Append(",\"a\":").Append(ReaderFind.JsStr(sb1))
                                    .Append(",\"m\":").Append(ReaderFind.JsStr(sm))
                                    .Append(",\"b\":").Append(ReaderFind.JsStr(sa)).Append('}');
                                shown++;
                            }
                            k++;
                            from = at + Math.Max(1, nq.Length);
                        }
                        res.Hits[i] = k;
                    }
                }
                list.Append(']');
                res.ListJson = list.ToString();
                return res;
            });
        }

        private async void OnFindQuery(string q)
        {
            if (currentBook == null) { return; }
            string key = (currentLibraryBook != null) ? currentLibraryBook.FilePath : currentBook.ExtractPath;
            if (findCacheBook != key)
            {
                lock (findTextCache) { findTextCache.Clear(); }
                findCacheBook = key;
            }
            findQuery = q;
            FindResult res = await ComputeFind(q);
            if (findQuery != q) { return; }
            findHits = res.Hits;
            int total = 0;
            foreach (int h in res.Hits) { total += h; }
            await RunScriptAsync("window.__fndBook&&window.__fndBook(" + total + ");window.__fndList&&window.__fndList(" + res.ListJson + ");");
        }

        // ذخیره‌ی تاریخچه‌ی جستجو (جدیدترین اول، حداکثر ۱۲ مورد)
        private void RememberSearch(string q)
        {
            q = (q ?? "").Trim();
            if (q.Length < 2) { return; }
            List<string> all = SearchHistory();
            all.RemoveAll(x => string.Equals(x, q, StringComparison.Ordinal));
            all.Insert(0, q);
            if (all.Count > 12) { all.RemoveRange(12, all.Count - 12); }
            AppSettings.Set("SearchHistory", string.Join("\n", all.ToArray()));
        }

        private static List<string> SearchHistory()
        {
            List<string> all = new List<string>();
            foreach (string line in AppSettings.Get("SearchHistory", "").Split('\n'))
            {
                string t = line.Trim();
                if (t.Length > 0) { all.Add(t); }
            }
            return all;
        }

        private static string SearchHistoryJs()
        {
            StringBuilder sb = new StringBuilder("[");
            List<string> all = SearchHistory();
            for (int i = 0; i < all.Count; i++)
            {
                if (i > 0) { sb.Append(','); }
                sb.Append(ReaderFind.JsStr(all[i]));
            }
            sb.Append(']');
            return sb.ToString();
        }

        // کلیک روی یک نتیجه‌ی فهرست: برو به همون فصل و همون نتیجه
        private void OnFindGoto(int chap, int k, string q)
        {
            if (currentBook == null || chap < 0 || chap >= currentBook.Chapters.Count) { return; }
            RememberSearch(q);
            if (chap >= contFirst && chap <= contLast && chap == listBoxChapters.SelectedIndex)
            {
                RunScriptAsync("window.__fndGoto&&window.__fndGoto('" + CssQuote(q) + "'," + chap + "," + k + ");");
                return;
            }
            pendingFindQ = q;
            pendingFindChap = chap;
            pendingFindK = k;
            if (listBoxChapters.SelectedIndex == chap) { listBoxChapters.SelectedIndex = -1; }
            listBoxChapters.SelectedIndex = chap;
        }

        // رسیدن به آخر/اول نتیجه‌های صفحه: برو سراغ فصل بعدی/قبلی که نتیجه داره
        private async void OnFindNext(int dir, string q)
        {
            if (currentBook == null) { return; }
            if (findHits == null || findQuery != q)
            {
                findQuery = q;
                FindResult res = await ComputeFind(q);
                findHits = res.Hits;
            }
            int[] hits = findHits;
            int n = hits.Length;
            int target = -1;
            if (dir >= 0)
            {
                for (int i = contLast + 1; i < n; i++) { if (hits[i] > 0) { target = i; break; } }
                if (target < 0) { for (int i = 0; i < contFirst && i < n; i++) { if (hits[i] > 0) { target = i; break; } } }
            }
            else
            {
                for (int i = Math.Min(contFirst - 1, n - 1); i >= 0; i--) { if (hits[i] > 0) { target = i; break; } }
                if (target < 0) { for (int i = n - 1; i > contLast; i--) { if (hits[i] > 0) { target = i; break; } } }
            }
            if (target < 0) { return; }
            pendingFindQ = q;
            pendingFindDir = dir;
            pendingFindChap = -1;
            pendingFindK = -1;
            if (listBoxChapters.SelectedIndex == target)
            {
                listBoxChapters.SelectedIndex = -1;
            }
            listBoxChapters.SelectedIndex = target;
        }

        private async void RunPendingFind()
        {
            string q = pendingFindQ;
            int dir = pendingFindDir;
            int chap = pendingFindChap;
            int k = pendingFindK;
            pendingFindQ = null;
            pendingFindChap = -1;
            pendingFindK = -1;
            if (q == null) { return; }
            await Task.Delay(180);
            if (chap >= 0 && k >= 0)
            {
                await RunScriptAsync("window.__fndGoto&&window.__fndGoto('" + CssQuote(q) + "'," + chap + "," + k + ");");
            }
            else
            {
                await RunScriptAsync("window.__fndReopen&&window.__fndReopen('" + CssQuote(q) + "'," + dir + ");");
            }
            if (findHits != null)
            {
                int total = 0;
                foreach (int h in findHits) { total += h; }
                await RunScriptAsync("window.__fndBook&&window.__fndBook(" + total + ");");
            }
        }

        private async void RunPendingAnchor()
        {
            int idx = pendingAnchorIdx;
            string frag = pendingAnchor;
            pendingAnchorIdx = -1;
            pendingAnchor = null;
            if (idx < 0)
            {
                return;
            }
            await Task.Delay(120);
            await RunScriptAsync("window.__rdrGoAnchor&&window.__rdrGoAnchor(" + idx + ",'" + CssQuote(frag) + "');");
        }

        // پیام‌هایی که از داخل صفحه‌ی کتاب می‌رسن: s = اسکرول، k = کلید F11/Esc، c = کلید میانبر
        private void Core_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string msg;
            try
            {
                msg = e.TryGetWebMessageAsString();
            }
            catch
            {
                return;
            }
            if (string.IsNullOrEmpty(msg))
            {
                return;
            }
            string[] p = msg.Split('|');
            int a;
            int b;
            int c;
            switch (p[0])
            {
                case "s":
                    if (p.Length == 4 && int.TryParse(p[1], out a) && int.TryParse(p[2], out b) && int.TryParse(p[3], out c))
                    {
                        OnScrollInfo(a, b, c);
                    }
                    break;
                case "k":
                    if (p.Length == 2 && int.TryParse(p[1], out a))
                    {
                        HandleBrowserKey(a);
                    }
                    break;
                case "pf":
                    if (p.Length == 3 && currentLibraryBook != null && pdfSource != null)
                    {
                        AppSettings.Set("ReadPos." + currentLibraryBook.Id, p[1] + "|" + p[2]);
                    }
                    break;
                case "pk":
                    if (p.Length == 2 && currentLibraryBook != null)
                    {
                        AppSettings.Set("PdfLook." + currentLibraryBook.Id, p[1] == "1" ? "1" : "0");
                    }
                    break;
                case "hla":
                    if (p.Length == 7 && currentLibraryBook != null && pdfSource == null && int.TryParse(p[2], out a) && int.TryParse(p[3], out b) && int.TryParse(p[4], out c))
                    {
                        OnHighlightAdded(p[1], a, b, c, Uri.UnescapeDataString(p[5]), Uri.UnescapeDataString(p[6]));
                    }
                    break;
                case "hld":
                    if (p.Length == 2 && currentLibraryBook != null)
                    {
                        MarkStore.RemoveHighlight(currentLibraryBook.Id, p[1]);
                    }
                    break;
                case "hlc":
                    if (p.Length == 3 && currentLibraryBook != null)
                    {
                        MarkStore.RecolorHighlight(currentLibraryBook.Id, p[1], Uri.UnescapeDataString(p[2]));
                    }
                    break;
                case "bmr":
                    if (p.Length == 4 && currentLibraryBook != null && pdfSource == null && int.TryParse(p[1], out a) && int.TryParse(p[2], out b))
                    {
                        OnBookmarkRequest(a, b, Uri.UnescapeDataString(p[3]));
                    }
                    break;
                case "bh":
                    OnBarsPeek();
                    break;
                case "qt":
                    if (p.Length == 2 && currentLibraryBook != null)
                    {
                        OnQuoteSaved(Uri.UnescapeDataString(p[1]));
                    }
                    break;
                case "tr":
                    if (p.Length == 2)
                    {
                        ReaderSelect.Translate(Uri.UnescapeDataString(p[1]));
                    }
                    break;
                case "fp":
                    if (p.Length == 4 && pdfSource == null)
                    {
                        int fx, fy;
                        int.TryParse(p[2], out fx);
                        int.TryParse(p[3], out fy);
                        OnFootnoteRequest(Uri.UnescapeDataString(p[1]), fx, fy);
                    }
                    break;
                case "fq":
                    if (p.Length == 2 && pdfSource == null)
                    {
                        OnFindQuery(Uri.UnescapeDataString(p[1]));
                    }
                    break;
                case "fn":
                    if (p.Length == 3 && pdfSource == null && int.TryParse(p[1], out a))
                    {
                        OnFindNext(a, Uri.UnescapeDataString(p[2]));
                    }
                    break;
                case "fh":
                    if (p.Length == 2)
                    {
                        RememberSearch(Uri.UnescapeDataString(p[1]));
                    }
                    break;
                case "fg":
                    if (p.Length == 4 && pdfSource == null)
                    {
                        int gc, gk;
                        if (int.TryParse(p[1], out gc) && int.TryParse(p[2], out gk))
                        {
                            OnFindGoto(gc, gk, Uri.UnescapeDataString(p[3]));
                        }
                    }
                    break;
                case "fx":
                    findHits = null;
                    findQuery = null;
                    break;
                case "lk":
                    if (p.Length == 2)
                    {
                        OnBookLink(Uri.UnescapeDataString(p[1]));
                    }
                    break;
                case "la":
                    if (p.Length == 3 && int.TryParse(p[1], out a))
                    {
                        int anchorIdx = (a >= 0) ? a : listBoxChapters.SelectedIndex;
                        GoToChapterAnchor(anchorIdx, Uri.UnescapeDataString(p[2]));
                    }
                    break;
                case "c":
                    if (p.Length == 5 && int.TryParse(p[1], out a))
                    {
                        HandleBrowserCombo(a, p[2] == "1", p[3] == "1", p[4] == "1");
                    }
                    break;
                case "pp":
                    if (p.Length == 3 && int.TryParse(p[1], out a) && int.TryParse(p[2], out b))
                    {
                        OnPdfPage(a, b);
                    }
                    break;
                case "cv":
                    if (p.Length == 2)
                    {
                        SavePdfCover(p[1]);
                    }
                    break;
                case "o":
                    if (p.Length == 2)
                    {
                        OnPdfOutline(p[1]);
                    }
                    break;
                case "z":
                    if (p.Length == 2)
                    {
                        SavePdfZoom(p[1]);
                    }
                    break;
                case "n":
                    if (p.Length == 2 && int.TryParse(p[1], out a))
                    {
                        OnPdfTotal(a);
                    }
                    break;
                case "i":
                    if (p.Length == 2)
                    {
                        SaveReaderImage(p[1]);
                    }
                    break;
            }
        }

        // راست‌کلیک روی عکس کتاب: ذخیره‌ی یه کپی از عکس (خود کتاب دست‌نخورده می‌مونه)
        private void SaveReaderImage(string encodedSrc)
        {
            try
            {
                string src = Uri.UnescapeDataString(encodedSrc ?? "");
                byte[] bytes = null;
                string ext = "png";
                string baseName = "image";
                if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = src.IndexOf(',');
                    int semi = src.IndexOf(';');
                    if (comma < 0 || semi < 0 || semi > comma || src.IndexOf("base64", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        return;
                    }
                    string mime = src.Substring(5, semi - 5).ToLowerInvariant();
                    ext = mime == "image/jpeg" ? "jpg" : (mime.StartsWith("image/", StringComparison.Ordinal) ? mime.Substring(6).Replace("svg+xml", "svg") : "png");
                    bytes = Convert.FromBase64String(src.Substring(comma + 1));
                }
                else if (src.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    string local = new Uri(src).LocalPath;
                    string root = currentBook != null ? currentBook.ExtractPath : null;
                    if (root == null || !File.Exists(local) || !Path.GetFullPath(local).StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                    ext = Path.GetExtension(local).TrimStart('.').ToLowerInvariant();
                    if (Array.IndexOf(new string[] { "jpg", "jpeg", "png", "webp", "gif", "bmp", "svg", "avif" }, ext) < 0)
                    {
                        return;
                    }
                    baseName = Path.GetFileNameWithoutExtension(local);
                    bytes = File.ReadAllBytes(local);
                }
                else
                {
                    return;
                }
                SaveFileDialog dlg = new SaveFileDialog();
                dlg.Title = Loc.T("ذخیره‌ی عکس");
                dlg.Filter = Loc.T("عکس") + " (*." + ext + ")|*." + ext;
                dlg.FileName = baseName + "." + ext;
                dlg.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (dlg.ShowDialog(this) == true)
                {
                    File.WriteAllBytes(dlg.FileName, bytes);
                    DarkMessageBox.Show(Loc.T("عکس ذخیره شد."), Loc.T("ذخیره‌ی عکس"), MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("ذخیره‌ی عکس انجام نشد.") + "\n" + ex.Message, Loc.T("ذخیره‌ی عکس"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ShutdownWebView()
        {
            try
            {
                webBrowser1.Dispose();
            }
            catch
            {
            }
            try
            {
                if (pagesFolder != null && Directory.Exists(pagesFolder))
                {
                    Directory.Delete(pagesFolder, true);
                }
            }
            catch
            {
            }
        }

        // اجرای یک اسکریپت توی صفحه‌ی کتاب. اگه نمایشگر آماده نباشه یا خطا بده null برمی‌گردونه
        private async Task<string> RunScriptAsync(string js)
        {
            try
            {
                if (webBrowser1.CoreWebView2 == null)
                {
                    return null;
                }
                return await webBrowser1.ExecuteScriptAsync(js);
            }
            catch
            {
                return null;
            }
        }

        // نتیجه‌ی اسکریپت به شکل JSON برمی‌گرده؛ اینجا به متن ساده تبدیل می‌شه
        private static string JsonToString(string json)
        {
            if (string.IsNullOrEmpty(json) || json == "null")
            {
                return null;
            }
            if (json.Length >= 2 && json[0] == '"' && json[json.Length - 1] == '"')
            {
                return json.Substring(1, json.Length - 2);
            }
            return json;
        }

        // ---- کلیدهای میانبر داخل صفحه‌ی کتاب ----
        private static bool TryParseCombo(string combo, out int vk, out bool ctrl, out bool shift, out bool alt)
        {
            vk = 0;
            ctrl = false;
            shift = false;
            alt = false;
            if (string.IsNullOrEmpty(combo))
            {
                return false;
            }
            string[] parts = combo.Split('+');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i] == "Ctrl") ctrl = true;
                else if (parts[i] == "Shift") shift = true;
                else if (parts[i] == "Alt") alt = true;
            }
            string name = parts[parts.Length - 1];
            if (name.Length == 1 && name[0] >= '0' && name[0] <= '9')
            {
                name = "D" + name;
            }
            else if (name.StartsWith("Num", StringComparison.Ordinal) && !name.StartsWith("NumPad", StringComparison.Ordinal) && name != "NumLock")
            {
                name = "NumPad" + name.Substring(3);
            }
            Key key;
            if (!Enum.TryParse<Key>(name, true, out key) || key == Key.None)
            {
                return false;
            }
            vk = KeyInterop.VirtualKeyFromKey(key);
            return vk > 0;
        }

        private string BuildShortcutKeyMapJs()
        {
            StringBuilder sb = new StringBuilder("{");
            foreach (ShortcutAction action in ShortcutService.Actions)
            {
                if (!action.Id.StartsWith("rd.", StringComparison.Ordinal))
                {
                    continue;
                }
                int vk;
                bool ctrl;
                bool shift;
                bool alt;
                if (!TryParseCombo(ShortcutService.Get(action.Id), out vk, out ctrl, out shift, out alt))
                {
                    continue;
                }
                sb.Append("'").Append(vk).Append(":").Append(ctrl ? 1 : 0).Append(shift ? 1 : 0).Append(alt ? 1 : 0).Append("':1,");
            }
            sb.Append("}");
            return sb.ToString();
        }

        private void PushShortcutsToPage()
        {
            if (currentBook == null || webBrowser1.CoreWebView2 == null)
            {
                return;
            }
            RunScriptAsync("window.__rdrKeys=" + BuildShortcutKeyMapJs() + ";");
        }

        // ---- فونت‌های شخصی و پیشنهادی ----
        // این فونت‌ها فقط برای خود برنامه ثبت می‌شن و موتور نمایش (WebView2) اون‌ها رو نمی‌بینه؛
        // برای همین فایل فونتِ انتخاب‌شده به صورت @font-face داخل صفحه گذاشته می‌شه.
        private string BuildFontFaceCss(string family)
        {
            if (string.IsNullOrEmpty(family))
            {
                return "";
            }
            string cached;
            if (fontFaceCache.TryGetValue(family, out cached))
            {
                return cached;
            }
            StringBuilder css = new StringBuilder();
            try
            {
                foreach (CustomFontInfo f in CustomFontService.GetAll())
                {
                    if (string.Equals(f.FamilyName, family, StringComparison.OrdinalIgnoreCase) && File.Exists(f.FullPath))
                    {
                        AppendFontFace(css, f.FamilyName, f.FullPath);
                    }
                }
                string recommendedFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EpubReaderApp", "RecommendedFonts");
                if (css.Length == 0 && Directory.Exists(recommendedFolder))
                {
                    foreach (string file in Directory.GetFiles(recommendedFolder))
                    {
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        if (ext != ".ttf" && ext != ".otf")
                        {
                            continue;
                        }
                        string fileFamily;
                        if (!recommendedFamilyCache.TryGetValue(file, out fileFamily))
                        {
                            fileFamily = CustomFontService.ReadFamilyName(file);
                            recommendedFamilyCache[file] = fileFamily;
                        }
                        if (string.Equals(fileFamily, family, StringComparison.OrdinalIgnoreCase))
                        {
                            AppendFontFace(css, fileFamily, file);
                        }
                    }
                }
            }
            catch
            {
            }
            string result = css.ToString();
            if (result.Length > 0)
            {
                fontFaceCache[family] = result;
            }
            return result;
        }

        private static void AppendFontFace(StringBuilder css, string family, string path)
        {
            byte[] data = File.ReadAllBytes(path);
            string lowerName = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            string weight = (lowerName.IndexOf("bold", StringComparison.Ordinal) >= 0) ? "700" : "400";
            string mime = path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ? "font/otf" : "font/ttf";
            css.Append("@font-face{font-family:'").Append(CssQuote(family)).Append("';font-weight:").Append(weight)
                .Append(";src:url(data:").Append(mime).Append(";base64,").Append(Convert.ToBase64String(data)).Append(");}");
        }

        private string EscapeForJs(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return "";
            }
            return s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "")
                .Replace("\n", "\\n")
                .Replace("\u2028", "\\u2028")
                .Replace("\u2029", "\\u2029");
        }
    }

}