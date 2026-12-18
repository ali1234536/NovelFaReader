using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Threading.Tasks;
using EpubReader.Models;
using EpubReader.Services;
using Microsoft.Win32;
using Microsoft.Web.WebView2.Core;
using System.Globalization;

namespace EpubReader
{

    public partial class LibraryWindow : Window
    {
        private List<Book> books = new List<Book>();

        private string currentTab = "all";

        // وقتی روی یکی از وضعیت‌ها (بعداً می‌خونم، در حال خواندن، ...) کلیک می‌شه، currentTab = "status" و اسم وضعیت اینجاست
        private string statusFilter = "";

        public static bool PrivateUnlockedThisSession = false;

        private Book heroBook;

        // اندازه‌ی کارت‌ها: با عرض پنجره تنظیم می‌شه تا ردیف‌ها یکدست پر بشن
        public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register("CardWidth", typeof(double), typeof(LibraryWindow), new PropertyMetadata(176.0));

        public static readonly DependencyProperty CoverHeightProperty = DependencyProperty.Register("CoverHeight", typeof(double), typeof(LibraryWindow), new PropertyMetadata(236.0));

        public double CardWidth
        {
            get { return (double)GetValue(CardWidthProperty); }
            set { SetValue(CardWidthProperty, value); }
        }

        public double CoverHeight
        {
            get { return (double)GetValue(CoverHeightProperty); }
            set { SetValue(CoverHeightProperty, value); }
        }

        // فقط وقتی تب عوض می‌شه یا برنامه تازه باز شده، کارت‌ها با انیمیشن ظاهر می‌شن (نه موقع تایپ در جستجو)
        private bool animateCards = false;

        // حالت مرتب‌سازی و نمای کتاب‌ها (شبکه‌ای / لیستی)
        private int sortMode = 0;

        // فیلتر فرمت: 0 = همه، 1 EPUB، 2 PDF، 3 کمیک، 4 MD، 5 TXT، 6 DOCX
        private int formatMode = 0;

        private static int FormatIndexOf(Book b)
        {
            string ext = Path.GetExtension(b.FilePath ?? "").ToLowerInvariant();
            switch (ext)
            {
                case ".epub": return 1;
                case ".pdf": return 2;
                case ".cbz":
                case ".cbr":
                case ".zip": return ArchiveBundle.IsBundle(b.FilePath) ? -1 : 3;
                case ".md":
                case ".markdown":
                case ".mdown": return 4;
                case ".txt":
                case ".text": return 5;
                case ".docx": return 6;
            }
            return 0;
        }

        private void cmbFormat_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbFormat == null)
            {
                return;
            }
            formatMode = Math.Max(0, cmbFormat.SelectedIndex);
            if (restoringView)
            {
                return;
            }
            AppSettings.Set("LibraryFormat", formatMode.ToString());
            AppSettings.Save();
            if (books != null)
            {
                ApplyFilter();
            }
        }

        private bool listView = false;

        private DataTemplate gridTemplate;

        private ItemsPanelTemplate gridPanel;

        public LibraryWindow()
        {
            InitializeComponent();
            Loc.Prepare(this);
            WindowMax.Attach(this, () => isFullScreen);
            System.Threading.Tasks.Task.Run(() => LibraryService.CleanupUnusedCovers());
            RefreshGreeting();
            // اگه برنامه از یه بازه‌ی زمانی به بعدی برسه (مثلاً از عصر به شب)، متن خودش عوض بشه
            System.Windows.Threading.DispatcherTimer greetingTimer = new System.Windows.Threading.DispatcherTimer();
            greetingTimer.Interval = TimeSpan.FromMinutes(1);
            greetingTimer.Tick += (object s, EventArgs ev) => RefreshGreeting();
            greetingTimer.Start();
            Closed += (object s, EventArgs ev) =>
            {
                isWindowClosed = true;
                greetingTimer.Stop();
                if (toastTimer != null) { toastTimer.Stop(); }
                if (dropWatchdog != null) { dropWatchdog.Stop(); }
                if (searchDebounceTimer != null) { searchDebounceTimer.Stop(); }
                try
                {
                    if (prewarmedReader != null)
                    {
                        prewarmedReader.Close();
                        prewarmedReader = null;
                    }
                }
                catch
                {
                }
            };
            contentPanel.SizeChanged += (object s, SizeChangedEventArgs ev) => UpdateCardSizes();
            gridTemplate = listBoxBooks.ItemTemplate;
            gridPanel = listBoxBooks.ItemsPanel;
            LoadViewPreferences();
            ApplyFilterAnimated(true);
            UpdateTabStyles();
            UpdateViewButtons();
            themeParticles = new ThemeParticleLayer();
            Grid.SetColumn(themeParticles, 1);
            // پشت محتوا (نه روش) تا افکت سایه‌ی کارت‌ها هر فریم دوباره محاسبه نشه
            rootGrid.Children.Insert(rootGrid.Children.IndexOf(contentPanel), themeParticles);
            RefreshAppThemeUi();
            RefreshProfileUi();
            UpdateLanguageButton();

            Closed += (s, ev) => { windowClosed = true; };
            Loaded += LibraryWindow_Loaded;
        }
        private void Profile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            SetBackdrop(true);

            WelcomeWindow win = new WelcomeWindow(ProfileService.HasProfile, ProfileService.UserName);
            win.Owner = this;
            win.ShowDialog();

            SetBackdrop(false);
            RefreshProfileUi();
        }
        private void Profile_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // جلوی کشیدن پنجره را می‌گیرد تا کلیک روی پروفایل از بین نرود
            e.Handled = true;
        }
        // اندازه‌ی حلقه‌ی پیشرفت دور عکس (باید با XAML یکی باشد)
        private const double RingSize = 72.0;
        private const double RingThickness = 3.0;

        private void btnGuide_Click(object sender, RoutedEventArgs e)
        {
            GuideWindow.ShowFor(this);
        }

        // کلیک روی نشان رتبه: دیالوگ همه‌ی رنک‌ها (کلیک نباید به کارت پروفایل برسه)
        private void Rank_MouseDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void Rank_MouseUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            RanksWindow.ShowFor(this);
        }

        private ThemeParticleLayer themeParticles;

        // شمارش خام کتاب‌های تمام‌شده‌ی کتابخونه‌ی فعلی (کتاب‌های خصوصی حساب نمی‌شن)
        private int LibraryFinishedCount()
        {
            return books == null ? 0 : books.Count((Book b) => !b.IsPrivate && b.IsCompleted);
        }

        // تعداد مؤثر برای رنک و رکورد = max(شمارش کتابخونه, کفِ بازیابی‌شده از بکاپ)
        private int CompletedCount()
        {
            return RankService.Effective(LibraryFinishedCount());
        }

        // اگه رتبه بالا رفته باشه تم‌های تازه باز می‌شن و جشن گرفته می‌شه
        private void CheckRankUp(int done)
        {
            int newRank = RankService.RankIndexFor(done);
            int oldMax = RankService.MaxRankReached;
            if (newRank <= oldMax)
            {
                return;
            }
            RankService.MaxRankReached = newRank;
            if (oldMax < 0 && newRank == 0)
            {
                return;
            }
            int fromRank = Math.Max(0, oldMax) + (oldMax < 0 ? 0 : 1);
            Dispatcher.BeginInvoke(new Action(() => AnnounceUnlocks(fromRank, newRank)), DispatcherPriority.ApplicationIdle);
        }

        // جشن XP فقط توی صفحه‌ی خانه: از آخرین سطحِ جشن‌گرفته‌شده تا الان
        private bool xpCelebrating;

        private void CheckXpCelebration(XpLevel now)
        {
            if (xpCelebrating)
            {
                return;
            }
            XpLevel before = XpRank.LevelFor(XpStore.CelebratedXp);
            if (before.Key == now.Key)
            {
                return;
            }
            int toXp = now.Xp;
            bool titleUp = now.TitleIndex > before.TitleIndex || now.EternityMarks > before.EternityMarks;
            List<string> names = new List<string>();
            foreach (CharacterTheme t in CharacterThemes.All)
            {
                int need = XpRank.XpTitleFor(t);
                if (need > before.TitleIndex && need <= now.TitleIndex && need > 0)
                {
                    names.Add(Loc.Q(t.Name));
                }
            }
            XpStore.CelebratedXp = toXp;
            if (!titleUp && names.Count == 0)
            {
                return;
            }
            xpCelebrating = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string msg = Loc.F("رتبه‌ات شد {0}!", Loc.Q(now.DisplayName));
                if (names.Count > 0)
                {
                    msg += "\n" + Loc.F("تم {0} برات باز شد.", string.Join(Loc.ListSeparator, names.ToArray()));
                }
                DarkMessageBox.Show(msg, Loc.T("ارتقای رتبه"), MessageBoxButton.OK, MessageBoxImage.Information);
                xpCelebrating = false;
            }), DispatcherPriority.ApplicationIdle);
        }

        private void AnnounceUnlocks(int fromRank, int toRank)
        {
            List<CharacterTheme> fresh = new List<CharacterTheme>();
            foreach (CharacterTheme t in CharacterThemes.All)
            {
                if (t.RequiredRank >= fromRank && t.RequiredRank <= toRank && t.RequiredRank > 0)
                {
                    fresh.Add(t);
                }
            }
            if (fresh.Count == 0)
            {
                return;
            }
            string names = "";
            for (int i = 0; i < fresh.Count; i++)
            {
                names += (i == 0 ? "" : (i == fresh.Count - 1 ? Loc.And : Loc.ListSeparator)) + Loc.Q(fresh[i].Name);
            }
            CharacterTheme best = fresh[fresh.Count - 1];
            MessageBoxResult answer = DarkMessageBox.Show(
                Loc.F("رتبه‌ات شد {0}!\nتم {1} برات باز شد.\n\nهمین الان تم {2} رو فعال کنم؟", Loc.Q(RankService.Get(toRank).Name), names, Loc.Q(best.Name)),
                Loc.T("تم جدید باز شد"), MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes)
            {
                ThemeManager.SetCharacter(best.Id, true);
                RefreshAppThemeUi();
            }
        }

        private void btnThemes_Click(object sender, RoutedEventArgs e)
        {
            CharacterThemeWindow.ShowFor(this, CompletedCount(), RefreshAppThemeUi);
        }

        // سلام بر اساس ساعت، لقب، تعداد کتاب‌ها و حلقه‌ی پیشرفت (تمام‌شده / همه). کتاب‌های خصوصی حساب نمی‌شوند
        private bool xpRekeyRunning;

        // یک‌بار (پس‌زمینه): ledger همه‌ی کتاب‌ها از Id به کلید محتوایی (هش فایل) می‌ره. کتاب‌هایی که فایلشون نیست بعداً موقع باز شدن منتقل می‌شن
        private async void RekeyXpLedgerAsync()
        {
            if (xpRekeyRunning || XpStore.Rekeyed || books == null)
            {
                return;
            }
            xpRekeyRunning = true;
            try
            {
                List<Book> snapshot = new List<Book>(books);
                List<KeyValuePair<string, string>> pairs = await Task.Run(() =>
                {
                    List<KeyValuePair<string, string>> found = new List<KeyValuePair<string, string>>();
                    foreach (Book b in snapshot)
                    {
                        if (b.IsPrivate || string.IsNullOrEmpty(b.Id) || string.IsNullOrEmpty(b.FilePath) || !File.Exists(b.FilePath))
                        {
                            continue;
                        }
                        try
                        {
                            found.Add(new KeyValuePair<string, string>(b.Id, XpLedger.ContentKeyFor(ReadingRecordStore.Sha256OfFile(b.FilePath))));
                        }
                        catch
                        {
                        }
                    }
                    return found;
                });
                foreach (KeyValuePair<string, string> p in pairs)
                {
                    XpStore.TransferLedger(p.Key, p.Value);
                }
                XpStore.Rekeyed = true;
            }
            catch
            {
            }
            finally
            {
                xpRekeyRunning = false;
            }
        }

        // کلید محتوایی (هش فایل) کتاب‌های غیرخصوصیِ موجود روی این دستگاه؛ لنگر ضد تقلبِ بازیابی بکاپ
        private async Task<HashSet<string>> LibraryContentKeysAsync()
        {
            List<Book> snapshot = new List<Book>(LibraryService.LoadBooks());
            return await Task.Run(() =>
            {
                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (Book b in snapshot)
                {
                    if (b.IsPrivate || string.IsNullOrEmpty(b.FilePath) || !File.Exists(b.FilePath))
                    {
                        continue;
                    }
                    try
                    {
                        keys.Add(XpLedger.ContentKeyFor(ReadingRecordStore.Sha256OfFile(b.FilePath)));
                    }
                    catch
                    {
                    }
                }
                return keys;
            });
        }

        private int claimSig = -1;
        private bool claimRunning;

        // ورودی‌های XPِ معلقِ بکاپ: هر وقت مجموعه‌ی کتاب‌ها عوض شد (و فقط اگه چیزی معلقه) کتاب‌های تازه حساب می‌شن
        private async void ClaimPendingXpAsync()
        {
            if (claimRunning || books == null || !XpStore.HasPending)
            {
                return;
            }
            int sig = books.Count;
            foreach (Book b in books)
            {
                sig = sig * 31 + (b.Id ?? "").GetHashCode();
            }
            if (sig == claimSig)
            {
                return;
            }
            claimRunning = true;
            try
            {
                HashSet<string> keys = await LibraryContentKeysAsync();
                claimSig = sig;
                int gained = XpStore.ClaimPending(keys);
                if (gained > 0)
                {
                    XpLevel lv = XpRank.LevelFor(XpStore.TotalXp);
                    txtRank.Text = lv.Icon + " " + lv.DisplayName;
                }
            }
            catch
            {
            }
            finally
            {
                claimRunning = false;
            }
        }

        private void UpdateProfileStats()
        {
            if (books == null) return;

            int total = books.Count((Book b) => !b.IsPrivate);
            int done = books.Count((Book b) => !b.IsPrivate && b.IsCompleted);

            txtProfileCount.Text = done > 0 ? Loc.FN("{0} کتاب · {1} تمام‌شده", total, total, done) : Loc.FN("{0} کتاب", total, total);
            // رنک و اعلام رتبه‌ی جدید از تعداد مؤثر حساب می‌شن (کفِ بکاپ هم حساب می‌شه)؛ شمارش‌های نمای کتابخونه خام می‌مونن
            int rankDone = RankService.Effective(done);
            CheckRankUp(rankDone);
            // رتبه‌ی نمایشی از XP (بعد از مهاجرت یک‌باره از رتبه‌ی قدیمی)؛ ستاره‌ها با پیشرفت داخل عنوان بالا می‌رن
            XpStore.MigrateIfNeeded(books, rankDone);
            RekeyXpLedgerAsync();
            ClaimPendingXpAsync();
            XpLevel xpLevel = XpRank.LevelFor(XpStore.TotalXp);
            txtRank.Text = xpLevel.Icon + " " + xpLevel.DisplayName;
            txtRank.ToolTip = Loc.F("{0} XP", XpStore.TotalXp) + (xpLevel.XpToNext > 0 ? " · " + Loc.F("{0} از {1} XP تا مرحله‌ی بعد", xpLevel.XpIntoStep, xpLevel.XpStepTotal) : "");
            CheckXpCelebration(xpLevel);
            txtThemeCount.Text = RankService.UnlockedCount() + "/" + CharacterThemes.VisibleCount();

            double fraction = total > 0 ? (double)done / total : 0.0;
            if (fraction <= 0.0)
            {
                ringProgress.Visibility = Visibility.Collapsed;
            }
            else
            {
                double circumference = Math.PI * (RingSize - RingThickness) / RingThickness;
                ringProgress.StrokeDashArray = new DoubleCollection(new double[] { fraction * circumference, circumference });
                ringProgress.Visibility = Visibility.Visible;
            }
        }

        private static BitmapImage defaultAvatarLogo;

        private void RefreshProfileUi()
        {
            string name = ProfileService.UserName;
            txtProfileName.Text = string.IsNullOrWhiteSpace(name) ? Loc.T("کتابخوان من") : name;
            RefreshAvatar();
            UpdateProfileStats();
        }

        // عکس کاربر (اگر گذاشته) یا لوگوی برنامه را داخل قاب نشان می‌دهد
        private void RefreshAvatar()
        {
            BitmapSource image = null;
            string path = ProfileService.AvatarPath;
            bool custom = false;
            if (path != null)
            {
                image = ProfileService.LoadAvatarImage(path);
                custom = image != null;
            }
            if (image == null)
            {
                if (defaultAvatarLogo == null)
                {
                    BitmapImage logo = new BitmapImage();
                    logo.BeginInit();
                    logo.UriSource = new Uri("pack://application:,,,/Assets/AppLogo.png", UriKind.Absolute);
                    logo.CacheOption = BitmapCacheOption.OnLoad;
                    logo.EndInit();
                    logo.Freeze();
                    defaultAvatarLogo = logo;
                }
                image = defaultAvatarLogo;
            }

            ImageBrush brush = new ImageBrush(image);
            brush.Stretch = Stretch.Uniform; // مثل SizeMode = Zoom در PictureBox: کل عکس داخل قاب دیده می‌شود
            brush.AlignmentX = AlignmentX.Center;
            brush.AlignmentY = AlignmentY.Center;
            avatarFrame.Background = brush;
            // با نگه‌داشتن ماوس روی عکس، کل عکس (بدون برش دایره) بزرگ و واضح نشان داده می‌شود
            Image big = new Image();
            big.Source = image;
            big.Stretch = Stretch.Uniform;
            big.MaxWidth = 220;
            big.MaxHeight = 220;
            RenderOptions.SetBitmapScalingMode(big, BitmapScalingMode.HighQuality);

            TextBlock hint = new TextBlock();
            hint.Text = Loc.T(custom ? "کلیک: تغییر عکس  |  کلیک راست: حذف عکس" : "کلیک: انتخاب عکس پروفایل");
            hint.FontSize = 11;
            hint.TextAlignment = TextAlignment.Center;
            hint.Margin = new Thickness(0, 8, 0, 0);

            StackPanel tipPanel = new StackPanel();
            tipPanel.FlowDirection = Loc.Flow;
            tipPanel.Children.Add(big);
            tipPanel.Children.Add(hint);

            ToolTip tip = new ToolTip();
            tip.Padding = new Thickness(8);
            tip.Content = tipPanel;
            avatarHost.ToolTip = tip;
            ToolTipService.SetInitialShowDelay(avatarHost, 350);
        }

        private void Avatar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // جلوی کشیدن پنجره و باز شدن پنجره‌ی تغییر اسم را می‌گیرد
            e.Handled = true;
        }

        private void Avatar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ChangeAvatar();
        }

        private void Avatar_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            RemoveAvatar();
        }

        private void Avatar_MouseEnter(object sender, MouseEventArgs e)
        {
            avatarOverlay.Visibility = Visibility.Visible;
        }

        private void Avatar_MouseLeave(object sender, MouseEventArgs e)
        {
            avatarOverlay.Visibility = Visibility.Collapsed;
        }

        private void ChangeAvatar()
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = Loc.T("انتخاب عکس پروفایل");
            dlg.Filter = Loc.T("تصاویر") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp";
            if (dlg.ShowDialog(this) != true)
            {
                return;
            }
            if (ProfileService.LoadAvatarImage(dlg.FileName) == null)
            {
                DarkMessageBox.Show(Loc.T("این عکس باز نشد. یه عکس JPG یا PNG انتخاب کن."), Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return;
            }
            if (!ProfileService.SaveAvatar(dlg.FileName))
            {
                DarkMessageBox.Show(Loc.T("ذخیره‌ی عکس انجام نشد. یه عکس دیگه امتحان کن."), Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return;
            }
            RefreshAvatar();
        }

        private void RemoveAvatar()
        {
            if (ProfileService.AvatarPath == null)
            {
                return;
            }
            MessageBoxResult result = DarkMessageBox.Show(Loc.T("عکس پروفایل حذف بشه و لوگوی برنامه برگرده؟"), Loc.T("حذف عکس"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                ProfileService.ClearAvatar();
                RefreshAvatar();
            }
        }
        private void LibraryWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= LibraryWindow_Loaded;

            PlayEntrance();
            Dispatcher.BeginInvoke(new Action(WarmUpReader), DispatcherPriority.ApplicationIdle);

            if (ProfileService.HasProfile)
            {
                OpenStartupFile();
                return;
            }

            SetBackdrop(true);

            WelcomeWindow win = new WelcomeWindow();
            win.Owner = this;
            bool? ok = win.ShowDialog();

            SetBackdrop(false);

            if (ok == true)
            {
                ProfileService.SaveName(win.EnteredName);
                RefreshProfileUi();
                if (!GuideWindow.Seen)
                {
                    GuideWindow.ShowFor(this);
                }
            }
            OpenStartupFile();
        }

        // ظاهر شدن نرم پنجره‌ی کتابخانه موقع باز شدن
        private void PlayEntrance()
        {
            try
            {
                QuadraticEase ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };

                sidebarPanel.Opacity = 0.0;
                sidebarPanel.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(420))) { EasingFunction = ease });

                TranslateTransform slide = new TranslateTransform(0.0, 16.0);
                contentPanel.RenderTransform = slide;
                contentPanel.Opacity = 0.0;
                DoubleAnimation fade = new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(460))) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = ease };
                fade.Completed += (object s2, EventArgs e2) =>
                {
                    contentPanel.BeginAnimation(UIElement.OpacityProperty, null);
                    contentPanel.Opacity = 1.0;
                    contentPanel.RenderTransform = Transform.Identity;
                };
                contentPanel.BeginAnimation(UIElement.OpacityProperty, fade);
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16.0, 0.0, new Duration(TimeSpan.FromMilliseconds(460))) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = ease });
            }
            catch
            {
                sidebarPanel.BeginAnimation(UIElement.OpacityProperty, null);
                sidebarPanel.Opacity = 1.0;
                contentPanel.BeginAnimation(UIElement.OpacityProperty, null);
                contentPanel.Opacity = 1.0;
            }
        }

        // اگه برنامه با یه فایل کتاب باز شده (دابل‌کلیک توی ویندوز)، همون فایل رو باز می‌کنه
        private void OpenStartupFile()
        {
            string path = App.StartupFile;
            App.StartupFile = null;
            OpenExternalFile(path);
        }

        // فایل کتاب رو (اگه توی کتابخونه نیست اضافه می‌کنه) و باز می‌کنه
        public async void OpenExternalFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return;
            }
            try
            {
                // فایل ممکنه هنوز در حال کپی/قفل باشه (مثلاً آنتی‌ویروس)؛ چند بار صبر می‌کنیم
                for (int wait = 0; wait < 10 && !File.Exists(path); wait++)
                {
                    await Task.Delay(200);
                }
                if (!File.Exists(path))
                {
                    LibraryService.LogOpen("[External] file not found: " + path);
                    DarkMessageBox.Show(Loc.T("فایل پیدا نشد:") + "\n" + path, Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Hand);
                    return;
                }
                LibraryService.LogOpen("[External] open: " + path);
                string libPath = path;
                Book target = LibraryService.LoadBooks().Find((Book b) => string.Equals(b.FilePath, libPath, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    Book importedBook = null;
                    for (int attempt = 0; attempt < 3 && importedBook == null; attempt++)
                    {
                        try
                        {
                            importedBook = await Task.Run(() => ImportEpub(libPath));
                        }
                        catch (IOException)
                        {
                            await Task.Delay(400);
                        }
                    }
                    if (importedBook == null)
                    {
                        importedBook = await Task.Run(() => ImportEpub(libPath));
                    }
                    LibraryService.AddOrUpdateBook(importedBook);
                    LoadLibrary();
                    target = LibraryService.LoadBooks().Find((Book b) => string.Equals(b.FilePath, libPath, StringComparison.OrdinalIgnoreCase));
                }
                if (target != null)
                {
                    OpenSingleBook(target);
                }
            }
            catch (Exception ex)
            {
                LibraryService.LogOpen("[External] FAILED: " + path + " | " + ex);
                DarkMessageBox.Show(Loc.T("خطا در باز کردن فایل:\n") + ex.Message + "\n\n" + path, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
            }
        }
        private void SetBackdrop(bool on)
        {
            // حذف BlurEffect تمام‌صفحه برای جلوگیری از افت فریم شدید هنگام باز و بسته شدن دیالوگ‌ها
            dimOverlay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (sidebarPanel.Effect != null) sidebarPanel.Effect = null;
            if (contentPanel.Effect != null) contentPanel.Effect = null;
        }
        // بازه‌ی روز: صبح (۵ تا ۱۲)، ظهر (۱۲ تا ۱۷)، عصر (۱۷ تا ۲۱)، شب (بقیه)
        private static string GetPeriod()
        {
            int h = DateTime.Now.Hour;
            if (h >= 5 && h < 12)
            {
                return "صبح";
            }
            if (h >= 12 && h < 17)
            {
                return "ظهر";
            }
            if (h >= 17 && h < 21)
            {
                return "عصر";
            }
            return "شب";
        }

        private void RefreshGreeting()
        {
            string period = GetPeriod();
            txtGreeting.Text = Loc.T(period + " بخیر");
            txtGreetingSub.Text = Loc.T(period + " چی می‌خونی؟");
        }

        private void UpdateHero(bool show)
        {
            heroBook = (show ? (from b in books
                                where !b.IsPrivate && b.IsInProgress
                                orderby b.LastOpenedDate descending
                                select b).FirstOrDefault() : null);
            if (heroBook == null)
            {
                heroCard.Visibility = Visibility.Collapsed;
                return;
            }
            heroCard.Visibility = Visibility.Visible;
            txtHeroTitle.Text = heroBook.DisplayTitle;
            txtHeroTitle.FlowDirection = Loc.Flow;
            Loc.FixTextDirection(txtHeroTitle);
            txtHeroChapter.Text = Loc.F("بخش {0} از {1}", heroBook.LastChapterDisplay, heroBook.TotalChapters);
            progressHero.BeginAnimation(RangeBase.ValueProperty, null);
            progressHero.SetResourceReference(Control.ForegroundProperty, heroBook.IsCompleted ? "SuccessColor" : "AccentColor");
            progressHero.Value = heroBook.ProgressPercent;
            if (animateCards && heroBook.ProgressPercent > 0.0)
            {
                DoubleAnimation fill = new DoubleAnimation(0.0, heroBook.ProgressPercent, new Duration(TimeSpan.FromMilliseconds(700)));
                fill.EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut };
                progressHero.BeginAnimation(RangeBase.ValueProperty, fill);
            }
            txtHeroPercent.Text = Math.Round(heroBook.ProgressPercent) + Loc.Percent;
            imgHeroCover.Source = LoadImage(heroBook.CoverImagePath, 320);
        }

        private static ImageSource LoadImage(string path, int decodeWidth = 0)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return null;
            }
            try
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                if (decodeWidth > 0)
                {
                    bmp.DecodePixelWidth = decodeWidth;
                }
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

        private void btnHeroContinue_Click(object sender, RoutedEventArgs e)
        {
            if (heroBook != null)
            {
                OpenSingleBook(heroBook);
            }
        }

        private void LoadLibrary()
        {
            selectedPaths.Clear();
            if (selBar != null)
            {
                selBar.Visibility = selectMode ? Visibility.Visible : Visibility.Collapsed;
            }
            LoadBooksOnly();
            ApplyFilter();
        }

        private void LoadBooksOnly()
        {
            books = LibraryService.LoadBooks();
            UpdateProfileStats();
        }

        // لیست رو با انیمیشن ظاهر شدن کارت‌ها می‌سازه
        private void ApplyFilterAnimated(bool reloadBooks)
        {
            if (reloadBooks)
            {
                LoadBooksOnly();
            }
            animateCards = true;
            ApplyFilter();
            Dispatcher.BeginInvoke(new Action(() => { animateCards = false; }), DispatcherPriority.ContextIdle);
        }

        private void UpdateCardSizes()
        {
            // حاشیه‌ها: ScrollViewer 8 + StackPanel 36 و 28 + کمی فضای اطمینان برای اسکرول‌بار
            double avail = contentPanel.ActualWidth - 8 - 64 - 14;
            if (avail <= 0)
            {
                return;
            }
            const double minCard = 176.0;
            const double gap = 20.0;
            int cols = Math.Max(1, (int)Math.Floor(avail / (minCard + gap)));
            double width = Math.Floor(avail / cols) - gap;
            width = Math.Max(140.0, Math.Min(260.0, width));
            CardWidth = width;
            CoverHeight = Math.Round(width * 236.0 / 176.0);
        }

        // ظاهر شدن نرم هر کارت: محو به پررنگ + کمی حرکت از پایین، با تأخیر کم بین کارت‌ها
        // عکس جلد موقع هاور بزرگ می‌شه؛ ClipToBounds فقط مستطیلی برش می‌ده و گوشه‌های گرد رو نمی‌گیره.
        // این برش گرد نمی‌ذاره عکس از گوشه‌های کارت بیرون بزنه
        private void CoverGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            Grid g = sender as Grid;
            if (g == null || e.NewSize.Width <= 0 || e.NewSize.Height <= 0)
            {
                return;
            }
            RectangleGeometry clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height + 30), 15, 15);
            clip.Freeze();
            g.Clip = clip;
        }

        private const int CardBatch = 24;
        private List<LibraryCardItem> pendingCards;
        private System.Collections.ObjectModel.ObservableCollection<LibraryCardItem> shownCards;
        private bool scrollHooked;

        // کارت‌ها تکه‌تکه ساخته می‌شن تا اسکرول و باز شدن کتابخونه سنگین نشه
        private void BooksScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            try
            {
                if (pendingCards == null || shownCards == null || shownCards.Count >= pendingCards.Count) { return; }
                if (booksScroll.ScrollableHeight - booksScroll.VerticalOffset > booksScroll.ViewportHeight * 1.5) { return; }
                int to = Math.Min(shownCards.Count + CardBatch, pendingCards.Count);
                for (int i = shownCards.Count; i < to; i++) { shownCards.Add(pendingCards[i]); }
            }
            catch { }
        }

        private void CardRoot_Loaded(object sender, RoutedEventArgs e)
        {
            FrameworkElement card = sender as FrameworkElement;
            if (card != null && selectedPaths.Count > 0)
            {
                try { ApplySelectionVisual(card); } catch { }
            }
            if (card == null || card.Opacity > 0.99)
            {
                return;
            }
            try
            {
                if (!animateCards)
                {
                    card.Opacity = 1.0;
                    return;
                }
                int index = 0;
                System.Collections.IList items = listBoxBooks.ItemsSource as System.Collections.IList;
                if (items != null)
                {
                    int found = items.IndexOf(card.DataContext);
                    if (found > 0)
                    {
                        index = found;
                    }
                }
                if (PerfHint.LowEnd || index >= 12) { card.Opacity = 1.0; return; }
                TimeSpan delay = TimeSpan.FromMilliseconds(index * 18);
                Duration duration = new Duration(TimeSpan.FromMilliseconds(230));

                TranslateTransform move = new TranslateTransform(0.0, 14.0);
                card.RenderTransform = move;
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14.0, 0.0, duration) { BeginTime = delay, EasingFunction = CardEntranceEase });

                DoubleAnimation fade = new DoubleAnimation(0.0, 1.0, duration) { BeginTime = delay, EasingFunction = CardEntranceEase };
                fade.Completed += (object s2, EventArgs e2) =>
                {
                    card.BeginAnimation(UIElement.OpacityProperty, null);
                    card.Opacity = 1.0;
                    card.RenderTransform = Transform.Identity;
                };
                card.BeginAnimation(UIElement.OpacityProperty, fade);
            }
            catch
            {
                card.BeginAnimation(UIElement.OpacityProperty, null);
                card.Opacity = 1.0;
            }
        }

        private void ApplyFilter()
        {
            if (books == null || listBoxBooks == null || heroCard == null)
            {
                return;
            }
            if (collectionsPanel != null && booksScroll != null)
            {
                bool collectionsTab = currentTab == "collections";
                collectionsPanel.Visibility = collectionsTab ? Visibility.Visible : Visibility.Collapsed;
                booksScroll.Visibility = collectionsTab ? Visibility.Collapsed : Visibility.Visible;
                if (statusBarBooks != null)
                {
                    bool statusTab = currentTab == "status";
                    statusBarBooks.Visibility = statusTab ? Visibility.Visible : Visibility.Collapsed;
                    if (statusTab)
                    {
                        BuildStatusChips(statusBarBooks, statusFilter);
                    }
                }
                if (collectionsTab)
                {
                    RefreshCollectionsPanel();
                    return;
                }
                UpdateCollectionsCount();
            }
            IEnumerable<Book> filteredBooks = books;
            if (currentTab == "private")
            {
                filteredBooks = filteredBooks.Where((Book book) => book.IsPrivate);
            }
            else
            {
                filteredBooks = filteredBooks.Where((Book book) => !book.IsPrivate);
                switch (currentTab)
                {
                    case "reading":
                        filteredBooks = filteredBooks.Where((Book book) => book.IsInProgress);
                        break;
                    case "completed":
                        filteredBooks = filteredBooks.Where((Book book) => book.IsCompleted);
                        break;
                    case "favorites":
                        filteredBooks = filteredBooks.Where((Book book) => book.IsFavorite);
                        break;
                    case "status":
                        filteredBooks = filteredBooks.Where((Book book) => string.Equals(book.CollectionName, statusFilter, StringComparison.OrdinalIgnoreCase));
                        break;
                    case "recent":
                        filteredBooks = from book in filteredBooks
                                        where !string.IsNullOrEmpty(book.LastOpenedDate)
                                        orderby book.LastOpenedDate descending
                                        select book;
                        break;
                }
            }
            if (formatMode > 0)
            {
                int fm = formatMode;
                filteredBooks = filteredBooks.Where((Book book) => FormatIndexOf(book) == fm);
            }
            string query = ((txtSearch.Text != null) ? txtSearch.Text.Trim() : "");
            bool isSearching = !string.IsNullOrEmpty(query);
            if (isSearching)
            {
                filteredBooks = filteredBooks.Where((Book book) => (book.DisplayTitle != null && book.DisplayTitle.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) || (book.Title != null && book.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
            }
            List<Book> bookList = SortBooks(filteredBooks.ToList());
            List<LibraryCardItem> cardItems = new List<LibraryCardItem>();
            if (currentTab == "all" && !isSearching)
            {
                IEnumerable<IGrouping<string, Book>> grouped = from book in bookList
                                                               where !string.IsNullOrEmpty(book.CollectionName)
                                                               group book by book.CollectionName;
                HashSet<string> groupedFilePaths = new HashSet<string>();
                foreach (IGrouping<string, Book> group in grouped)
                {
                    List<Book> groupBooks = group.OrderBy((Book book) => book.DisplayTitle, NaturalStringComparer.Instance).ToList();
                    foreach (Book gb in groupBooks)
                    {
                        groupedFilePaths.Add(gb.FilePath);
                    }
                    Book coverBook = groupBooks.FirstOrDefault((Book book) => !string.IsNullOrEmpty(book.CoverImagePath)) ?? groupBooks.First();
                    int doneCount = groupBooks.Count((Book book) => book.IsCompleted);
                    cardItems.Add(new LibraryCardItem
                    {
                        IsCollection = true,
                        Title = group.Key,
                        CoverImagePath = coverBook.CoverImagePath,
                        SubtitleText = Loc.FN("{0} جلد", groupBooks.Count, groupBooks.Count),
                        ProgressText = Loc.F("{0} از {1} جلد تموم شده", doneCount, groupBooks.Count),
                        ProgressPercent = groupBooks.Average((Book book) => book.ProgressPercent),
                        IsCompleted = (doneCount == groupBooks.Count),
                        PercentText = ((doneCount == groupBooks.Count) ? 100 : (int)Math.Min(99.0, Math.Floor(groupBooks.Average((Book book) => book.ProgressPercent)))) + Loc.Percent,
                        CollectionName = group.Key,
                        CollectionBooks = groupBooks
                    });
                }
                foreach (Book b in bookList)
                {
                    if (!groupedFilePaths.Contains(b.FilePath))
                    {
                        cardItems.Add(BuildSingleCard(b));
                    }
                }
            }
            else
            {
                foreach (Book b2 in bookList)
                {
                    cardItems.Add(BuildSingleCard(b2));
                }
            }
            pendingCards = cardItems;
            shownCards = new System.Collections.ObjectModel.ObservableCollection<LibraryCardItem>();
            int firstBatch = Math.Min(CardBatch, cardItems.Count);
            for (int ci = 0; ci < firstBatch; ci++) { shownCards.Add(cardItems[ci]); }
            listBoxBooks.ItemsSource = shownCards;
            if (!scrollHooked) { scrollHooked = true; booksScroll.ScrollChanged += BooksScroll_ScrollChanged; }
            txtEmpty.Visibility = ((cardItems.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
            UpdateHero(currentTab == "all" && !isSearching);
            UpdateStats();
            statsStrip.Visibility = ((currentTab == "all" && !isSearching && books.Any((Book book) => !book.IsPrivate)) ? Visibility.Visible : Visibility.Collapsed);
            string section = (currentTab == "status") ? statusFilter : GetSectionTitle(currentTab);
            txtSectionTitle.Text = Loc.T(isSearching ? "نتایج جستجو" : section);
            txtSectionCount.Text = Loc.FN("{0} کتاب", bookList.Count, bookList.Count);
        }

        private static string GetSectionTitle(string tab)
        {
            switch (tab)
            {
                case "reading":
                    return "در حال مطالعه";
                case "completed":
                    return "تمام\u200cشده";
                case "favorites":
                    return "علاقه\u200cمندی\u200cها";
                case "recent":
                    return "اخیرا\u064b بازشده";
                case "private":
                    return "کتاب\u200cهای خصوصی";
                default:
                    return "کتاب\u200cهای من";
            }
        }

        private LibraryCardItem BuildSingleCard(Book b)
        {
            string progress = (string.IsNullOrEmpty(b.LastOpenedDate) ? Loc.FN("{0} بخش · شروع نشده", b.TotalChapters, b.TotalChapters) : Loc.F("بخش {0} از {1}", b.LastChapterDisplay, b.TotalChapters));
            LibraryCardItem libraryCardItem = new LibraryCardItem();
            libraryCardItem.IsCollection = false;
            libraryCardItem.Title = b.DisplayTitle;
            libraryCardItem.CoverImagePath = b.CoverImagePath;
            libraryCardItem.SubtitleText = Loc.FN("{0} بخش", b.TotalChapters, b.TotalChapters);
            libraryCardItem.ProgressText = progress;
            libraryCardItem.ProgressPercent = b.ProgressPercent;
            libraryCardItem.SingleBook = b;
            libraryCardItem.IsCompleted = b.IsCompleted;
            libraryCardItem.IsFavorite = b.IsFavorite;
            libraryCardItem.PercentText = b.PercentDisplay + Loc.Percent;
            return libraryCardItem;
        }

        private void TabButton_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button == null)
            {
                return;
            }
            string targetTab = button.Tag.ToString();
            if (targetTab == "private" && !PrivateUnlockedThisSession)
            {
                if (!PinWindow.Authenticate())
                {
                    return;
                }
                if (PinWindow.ForgotPinPerformed)
                {
                    PinWindow.ForgotPinPerformed = false;
                    LoadBooksOnly();
                }
                PrivateUnlockedThisSession = true;
            }
            currentTab = targetTab;
            UpdateTabStyles();
            ApplyFilterAnimated(false);
        }

        private void UpdateTabStyles()
        {
            Brush selectedBrush = (Brush)FindResource("AccentColorDark");
            SolidColorBrush normalBrush = Brushes.Transparent;
            Brush selectedText = (Brush)FindResource("OnAccentDark");
            Brush normalText = (Brush)FindResource("TextMuted");
            SetTabAppearance(btnTabAll, "all", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabFav, "favorites", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabReading, "reading", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabCompleted, "completed", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabRecent, "recent", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabCollections, "collections", selectedBrush, normalBrush, selectedText, normalText);
            SetTabAppearance(btnTabPrivate, "private", selectedBrush, normalBrush, selectedText, normalText);
        }

        private void SetTabAppearance(Button button, string tabKey, Brush selectedBg, Brush normalBg, Brush selectedFg, Brush normalFg)
        {
            bool isSelected = currentTab == tabKey || (tabKey == "collections" && currentTab == "status");
            button.Background = (isSelected ? selectedBg : normalBg);
            button.Foreground = (isSelected ? selectedFg : normalFg);
            button.FontWeight = (isSelected ? FontWeights.SemiBold : FontWeights.Normal);
        }

        private void btnShortcuts_Click(object sender, RoutedEventArgs e)
        {
            ShortcutsWindow.ShowFor(this);
        }

        private void btnAccent_Click(object sender, RoutedEventArgs e)
        {
            AccentWindow.ShowFor(this, RefreshAppThemeUi);
        }

        private void btnAbout_Click(object sender, RoutedEventArgs e)
        {
            AboutWindow.ShowFor(this);
        }

        // ---------- زبان برنامه ----------
        private void UpdateLanguageButton()
        {
            txtLanguage.Text = Loc.IsEnglish ? "EN" : "FA";
        }

        private void btnLanguage_Click(object sender, RoutedEventArgs e)
        {
            ContextMenu menu = new ContextMenu();
            menu.FlowDirection = FlowDirection.LeftToRight;

            MenuItem faItem = new MenuItem();
            faItem.Header = (Loc.IsEnglish ? "      " : "\u2713   ") + "\u0641\u0627\u0631\u0633\u06CC";
            faItem.Click += (object s, RoutedEventArgs args) => ChangeLanguage(Loc.Fa);
            menu.Items.Add(faItem);

            MenuItem enItem = new MenuItem();
            enItem.Header = (Loc.IsEnglish ? "\u2713   " : "      ") + "English";
            enItem.Click += (object s, RoutedEventArgs args) => ChangeLanguage(Loc.En);
            menu.Items.Add(enItem);

            menu.PlacementTarget = btnLanguage;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
            e.Handled = true;
        }

        // زبان رو عوض و ذخیره می‌کنه و کل کتابخونه رو همون لحظه با زبان جدید دوباره می‌سازه
        private void ChangeLanguage(string lang)
        {
            if (lang == Loc.Lang)
            {
                return;
            }
            Loc.SetLanguage(lang);
            ApplyLanguage();
        }

        private void ApplyLanguage()
        {
            FlowDirection = Loc.Flow;
            // متن‌های ثابت XAML (سایدبار، دکمه‌ها، آیتم‌های مرتب‌سازی و ...)
            Loc.Translate(this);
            // متن‌هایی که کد برنامه می‌سازه
            RefreshGreeting();
            RefreshProfileUi();
            RefreshAppThemeUi();
            UpdateLanguageButton();
            if (books != null)
            {
                ApplyFilter();
            }
            // لیست مرتب‌سازی: متن انتخاب‌شده هم عوض بشه
            if (cmbSort != null)
            {
                ComboBoxItem selected = cmbSort.SelectedItem as ComboBoxItem;
                if (selected != null)
                {
                    restoringView = true;
                    try
                    {
                        int index = cmbSort.SelectedIndex;
                        cmbSort.SelectedIndex = -1;
                        cmbSort.SelectedIndex = index;
                    }
                    finally
                    {
                        restoringView = false;
                    }
                }
            }
            // پنجره‌ی خوانشِ از قبل آماده‌شده با زبان قبلی ساخته شده؛ دوباره ساخته می‌شه
            try
            {
                if (prewarmedReader != null)
                {
                    prewarmedReader.Close();
                    prewarmedReader = null;
                }
            }
            catch
            {
                prewarmedReader = null;
            }
            Dispatcher.BeginInvoke(new Action(PrewarmReaderWindow), DispatcherPriority.ApplicationIdle);
        }

        // ---------- پشتیبان‌گیری و بازیابی (رنک، آواتار، اسم و فونت‌های شخصی) ----------
        private bool backupBusy;

        private void SetBackupBusy(bool busy, string text)
        {
            backupBusy = busy;
            btnBackupCreate.IsEnabled = !busy;
            btnBackupRestore.IsEnabled = !busy;
            if (busy)
            {
                ShowBusy(text, 0.0);
            }
            else
            {
                HideBusy();
            }
        }

        private async void btnBackupCreate_Click(object sender, RoutedEventArgs e)
        {
            if (backupBusy)
            {
                return;
            }
            SaveFileDialog dlg = new SaveFileDialog
            {
                Title = Loc.T("ذخیره‌ی بکاپ"),
                Filter = BackupService.FileFilter,
                DefaultExt = BackupFormat.Extension,
                AddExtension = true,
                FileName = BackupService.DefaultFileName(),
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(this) != true)
            {
                return;
            }

            SetBackupBusy(true, "در حال ساخت بکاپ…");
            try
            {
                bool avatarSkipped;
                int fontsSkipped;
                BackupData data = BackupService.Collect(LibraryFinishedCount(), out avatarSkipped, out fontsSkipped);
                await BackupService.ExportAsync(dlg.FileName, data);

                List<string> lines = new List<string>();
                lines.Add(Loc.T("بکاپ با موفقیت ساخته شد."));
                lines.Add(Loc.F("رنک: {0}", Loc.Q(RankService.Get(Math.Max(0, data.MaxRank)).Name)) + Loc.ListSeparator + Loc.F("کتاب‌های تمام‌شده: {0}", data.FinishedBooks));
                lines.Add(Loc.F("تعداد فونت‌ها: {0}", data.Fonts.Count) + Loc.ListSeparator + Loc.T(data.Avatar != null ? "آواتار: دارد" : "آواتار: ندارد"));
                if (fontsSkipped > 0)
                {
                    lines.Add(Loc.FN("{0} فونت به‌خاطر خراب بودن یا بزرگی داخل بکاپ نرفت.", fontsSkipped, fontsSkipped));
                }
                if (avatarSkipped)
                {
                    lines.Add(Loc.T("آواتار به‌خاطر خراب بودن یا بزرگی داخل بکاپ نرفت."));
                }
                DarkMessageBox.Show(string.Join("\n", lines), Loc.T("ایجاد بکاپ"), MessageBoxButton.OK, MessageBoxImage.Asterisk);
            }
            catch (BackupException ex)
            {
                DarkMessageBox.Show(Loc.T("ساخت بکاپ انجام نشد:") + "\n" + BackupService.Describe(ex), Loc.T("ایجاد بکاپ"), MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("ساخت بکاپ انجام نشد:") + "\n" + ex.Message, Loc.T("ایجاد بکاپ"), MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            finally
            {
                SetBackupBusy(false, null);
            }
        }

        private async void btnBackupRestore_Click(object sender, RoutedEventArgs e)
        {
            if (backupBusy)
            {
                return;
            }
            OpenFileDialog dlg = new OpenFileDialog
            {
                Title = Loc.T("انتخاب فایل بکاپ"),
                Filter = BackupService.FileFilter,
                Multiselect = false
            };
            if (dlg.ShowDialog(this) != true)
            {
                return;
            }

            SetBackupBusy(true, "در حال بررسی بکاپ…");
            try
            {
                // اول اعتبارسنجی کامل؛ تا تموم نشه هیچ چیزی روی برنامه اعمال نمی‌شه
                BackupData data;
                try
                {
                    data = await BackupService.InspectAsync(dlg.FileName);
                }
                catch (BackupException ex)
                {
                    DarkMessageBox.Show(BackupService.Describe(ex), Loc.T("بازیابی از بکاپ"), MessageBoxButton.OK, MessageBoxImage.Hand);
                    return;
                }
                catch (Exception ex)
                {
                    DarkMessageBox.Show(Loc.T("خوندن فایل بکاپ انجام نشد.") + "\n" + ex.Message, Loc.T("بازیابی از بکاپ"), MessageBoxButton.OK, MessageBoxImage.Hand);
                    return;
                }

                HideBusy();
                if (!DarkMessageBox.ShowChoice(BackupService.BuildPreviewText(data), "بازیابی از بکاپ", "بازیابی کن", "لغو", MessageBoxImage.Question))
                {
                    return;
                }

                ShowBusy(Loc.T("در حال بازیابی…"), 0.0);
                BackupRestoreResult result;
                Mouse.OverrideCursor = Cursors.Wait;
                try
                {
                    HashSet<string> keys = await LibraryContentKeysAsync();
                    result = BackupService.Apply(data, LibraryFinishedCount(), keys);
                }
                finally
                {
                    Mouse.OverrideCursor = null;
                }

                // رابط کاربری بدون ری‌استارت تازه می‌شه: پروفایل، آواتار، رنک و فونت‌ها (پنجره‌ی خوانش دوباره ساخته می‌شه)
                LoadLibrary();
                RefreshProfileUi();
                ResetPrewarmedReader();
                DarkMessageBox.ShowChoice(BackupService.BuildResultText(result), "بازیابی انجام شد", "بستن", null, MessageBoxImage.Asterisk);
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("بازیابی انجام نشد:") + "\n" + ex.Message, Loc.T("بازیابی از بکاپ"), MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            finally
            {
                SetBackupBusy(false, null);
            }
        }

        // پنجره‌ی خوانشِ از قبل آماده‌شده فهرست فونت‌ها رو موقع ساخته شدن گرفته؛ بعد از تغییر فونت‌ها دوباره ساخته می‌شه
        private void ResetPrewarmedReader()
        {
            try
            {
                if (prewarmedReader != null)
                {
                    prewarmedReader.Close();
                    prewarmedReader = null;
                }
            }
            catch
            {
                prewarmedReader = null;
            }
            Dispatcher.BeginInvoke(new Action(PrewarmReaderWindow), DispatcherPriority.ApplicationIdle);
        }

        // ---------- مجموعه‌ها: ساختن دستی مجموعه با اسم دلخواه و گذاشتن EPUB توش ----------
        private List<CollectionRow> BuildCollectionRows(bool applySearch)
        {
            CollectionRegistry.EnsurePresets();
            string query = (applySearch && txtSearch != null && txtSearch.Text != null) ? txtSearch.Text.Trim() : "";
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in CollectionRegistry.Load())
            {
                counts[name] = 0;
            }
            foreach (Book b in books)
            {
                if (string.IsNullOrEmpty(b.CollectionName))
                {
                    continue;
                }
                int n;
                counts.TryGetValue(b.CollectionName, out n);
                counts[b.CollectionName] = n + ((!b.IsPrivate || PrivateUnlockedThisSession) ? 1 : 0);
            }
            // مجموعه‌های وضعیت (بعداً می‌خونم، ...) بالای صفحه به شکل دکمه نشون داده می‌شن، نه توی لیست
            HashSet<string> presetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (applySearch)
            {
                foreach (string preset in CollectionRegistry.Presets)
                {
                    presetNames.Add(Loc.T(preset));
                }
            }
            List<CollectionRow> rows = new List<CollectionRow>();
            foreach (KeyValuePair<string, int> kv in counts)
            {
                if (presetNames.Contains(kv.Key))
                {
                    continue;
                }
                if (query.Length > 0 && kv.Key.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                rows.Add(new CollectionRow { Name = kv.Key, Count = kv.Value });
            }
            rows.Sort((CollectionRow x, CollectionRow y) => NaturalStringComparer.Instance.Compare(x.Name, y.Name));
            return rows;
        }

        // دکمه‌های افقی بالا: همه‌ی مجموعه‌ها + وضعیت‌ها (با تعداد کتاب). selected = null یعنی «همه‌ی مجموعه‌ها»
        private void BuildStatusChips(Panel host, string selected)
        {
            if (host == null)
            {
                return;
            }
            host.Children.Clear();
            CollectionRegistry.EnsurePresets();
            host.Children.Add(MakeStatusChip(Loc.T("همه‌ی مجموعه‌ها"), "", selected == null));
            foreach (string preset in CollectionRegistry.Presets)
            {
                string name = Loc.T(preset);
                int count = 0;
                foreach (Book b in books)
                {
                    if (!b.IsPrivate && string.Equals(b.CollectionName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
                host.Children.Add(MakeStatusChip(name + "  ·  " + count, name, selected != null && string.Equals(selected, name, StringComparison.OrdinalIgnoreCase)));
            }
            if (selected != null && selected.Length > 0 && ReferenceEquals(host, statusBarBooks))
            {
                // دکمه‌ی افزودن: فایل‌های کتاب رو انتخاب می‌کنی و مستقیم توی همین بخش گذاشته می‌شن
                Button add = new Button();
                add.Content = "＋  " + Loc.T("افزودن کتاب به این بخش");
                add.Style = (Style)FindResource("ModernButton");
                add.Padding = new Thickness(14, 7, 14, 7);
                add.Margin = new Thickness(8, 0, 8, 8);
                add.Click += (object s2, RoutedEventArgs e2) => AddFilesToCollection(statusFilter);
                host.Children.Add(add);
            }
        }

        private Button MakeStatusChip(string text, string name, bool selected)
        {
            Button chip = new Button();
            chip.Content = text;
            chip.Tag = name;
            chip.Style = (Style)FindResource(selected ? "ModernButton" : "SoftButton");
            chip.Padding = new Thickness(14, 7, 14, 7);
            chip.Margin = new Thickness(0, 0, 8, 8);
            chip.Click += StatusChip_Click;
            return chip;
        }

        private void StatusChip_Click(object sender, RoutedEventArgs e)
        {
            Button chip = sender as Button;
            if (chip == null)
            {
                return;
            }
            string name = (chip.Tag as string) ?? "";
            if (name.Length == 0)
            {
                currentTab = "collections";
                statusFilter = "";
            }
            else
            {
                currentTab = "status";
                statusFilter = name;
            }
            UpdateTabStyles();
            ApplyFilterAnimated(false);
        }

        private void UpdateCollectionsCount()
        {
            if (txtCollectionsCount == null)
            {
                return;
            }
            int n = BuildCollectionRows(false).Count;
            txtCollectionsCount.Text = n > 0 ? n.ToString() : "";
        }

        private void RefreshCollectionsPanel()
        {
            List<CollectionRow> rows = BuildCollectionRows(true);
            BuildStatusChips(statusBarColl, null);
            collectionList.ItemsSource = null;
            collectionList.ItemsSource = rows;
            txtCollectionsEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            txtCollectionsTotal.Text = rows.Count > 0 ? Loc.FN("{0} مجموعه", rows.Count, rows.Count) : "";
            UpdateCollectionsCount();
        }

        // پیام خطا برای اسم نامعتبر، یا null اگه اسم درسته. keepName اسمیه که مجاز به تکرارشه (موقع تغییر نام)
        private string ValidateCollectionName(string name, string keepName)
        {
            string t = (name ?? "").Trim();
            if (t.Length == 0)
            {
                return Loc.T("اسم مجموعه نمی‌تونه خالی باشه.");
            }
            if (t.Length > 60)
            {
                return Loc.T("اسم مجموعه خیلی طولانیه (حداکثر ۶۰ حرف).");
            }
            if (keepName != null && string.Equals(t, keepName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            foreach (CollectionRow r in BuildCollectionRows(false))
            {
                if (string.Equals(r.Name, t, StringComparison.OrdinalIgnoreCase))
                {
                    return Loc.T("یه مجموعه با این اسم از قبل هست.");
                }
            }
            return null;
        }

        private void btnCollectionNew_Click(object sender, RoutedEventArgs e)
        {
            string name = NameInputWindow.Ask(this, "مجموعه‌ی جدید", "اسم مجموعه رو بنویس:", "", (string n) => ValidateCollectionName(n, null));
            if (name == null)
            {
                return;
            }
            CollectionRegistry.Add(name);
            RefreshCollectionsPanel();
            MessageBoxResult answer = DarkMessageBox.Show(Loc.F("مجموعه‌ی «{0}» ساخته شد.\nهمین الان فایل‌های کتاب رو بهش اضافه کنم؟", name), Loc.T("مجموعه‌ها"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                AddFilesToCollection(name);
            }
        }

        private void AddFilesToCollection(string collectionName)
        {
            OpenFileDialog ofd = new OpenFileDialog
            {
                Filter = Loc.T("کتاب‌ها (EPUB، PDF، TXT، Markdown، DOCX، CBZ، ZIP)") + "|" + BookConverter.DialogPatterns,
                Title = Loc.T("انتخاب فایل‌های کتاب برای این مجموعه"),
                Multiselect = true
            };
            if (ofd.ShowDialog() != true)
            {
                return;
            }
            AddEpubFiles(ofd.FileNames, collectionName);
        }

        private static CollectionRow RowOf(object sender)
        {
            FrameworkElement el = sender as FrameworkElement;
            return (el != null) ? el.DataContext as CollectionRow : null;
        }

        private void CollectionAdd_Click(object sender, RoutedEventArgs e)
        {
            CollectionRow row = RowOf(sender);
            if (row != null)
            {
                AddFilesToCollection(row.Name);
            }
        }

        private void CollectionOpen_Click(object sender, RoutedEventArgs e)
        {
            CollectionRow row = RowOf(sender);
            if (row != null)
            {
                OpenCollection(row.Name);
            }
        }

        private void CollectionRename_Click(object sender, RoutedEventArgs e)
        {
            CollectionRow row = RowOf(sender);
            if (row == null)
            {
                return;
            }
            string oldName = row.Name;
            string newName = NameInputWindow.Ask(this, "تغییر نام مجموعه", "اسم تازه رو بنویس:", oldName, (string n) => ValidateCollectionName(n, oldName));
            if (newName == null || newName == oldName)
            {
                return;
            }
            LibraryService.RenameCollection(oldName, newName);
            ApplyFilterAnimated(true);
        }

        private void CollectionDelete_Click(object sender, RoutedEventArgs e)
        {
            CollectionRow row = RowOf(sender);
            if (row == null)
            {
                return;
            }
            MessageBoxResult answer = DarkMessageBox.Show(Loc.F("مجموعه‌ی «{0}» حذف بشه؟\n(کتاب‌ها توی کتابخونه می‌مونن و فایل‌های کتاب پاک نمی‌شن)", row.Name), Loc.T("حذف مجموعه"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
            LibraryService.DeleteCollection(row.Name);
            ApplyFilterAnimated(true);
        }

        // ---------- ترفندهای مخفی کتابخانه (پشت صحنه) ----------
        // حروفی که کاربر پشت‌سرهم و به ترتیب می‌زنه توی یک حافظه‌ی پنهان نگه داشته می‌شه (حتی یکی‌یکی و با مکث)
        private string secretKeys = "";

        private static readonly string[][] secretThemeCodes = new string[][]
        {
            new string[] { "BEAKO", "beatrice" },
            new string[] { "OTTO", "otto" },
            new string[] { "VICE", "gta" },
            new string[] { "GTA", "gta" },
            new string[] { "JULIUS", "julius" },
            new string[] { "JUKULIUS", "julius" },
            new string[] { "JUUKULIUS", "julius" },
            new string[] { "EMT", "emilia" },
            new string[] { "TEA", "echidna" },
            new string[] { "TSUGI", "tsugi" },
            new string[] { "PEIDE", "reif" }
        };

        // اگه این کلید آخرین حرف یک ترفند باشه true برمی‌گردونه (و خودش کلید رو می‌خوره)
        private bool TrackSecretKeys(KeyEventArgs e)
        {
            Key k = e.Key;
            if (k == Key.System)
            {
                k = e.SystemKey;
            }
            else if (k == Key.ImeProcessed)
            {
                k = e.ImeProcessedKey;
            }
            else if (k == Key.DeadCharProcessed)
            {
                k = e.DeadCharProcessedKey;
            }

            switch (k)
            {
                case Key.None:
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LWin:
                case Key.RWin:
                case Key.CapsLock:
                case Key.System:
                case Key.ImeProcessed:
                case Key.DeadCharProcessed:
                    return false;
            }
            if (e.IsRepeat)
            {
                return false;
            }
            ModifierKeys mods = Keyboard.Modifiers;
            if ((mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0 || k < Key.A || k > Key.Z)
            {
                // هر کلید دیگه‌ای (عدد، فاصله، فلش و ...) زنجیره رو قطع می‌کنه
                secretKeys = "";
                return false;
            }

            secretKeys += (char)('A' + (k - Key.A));
            if (secretKeys.Length > 16)
            {
                secretKeys = secretKeys.Substring(secretKeys.Length - 16);
            }
            foreach (string[] code in secretThemeCodes)
            {
                if (secretKeys.EndsWith(code[0], StringComparison.Ordinal))
                {
                    secretKeys = "";
                    CharacterTheme target = CharacterThemes.Find(code[1]);
                    if (target == null || RankService.IsUnlocked(target))
                    {
                        // این تم قبلاً باز شده: تایپ عادی ادامه پیدا می‌کنه و هیچ اتفاقی نمی‌افته
                        return false;
                    }
                    SecretTyped(code[1], code[0].Length);
                    return true;
                }
            }
            return false;
        }

        private void SecretTyped(string themeId, int letters)
        {
            // اگه حروف توی کادر جستجو تایپ شده بودن، از اونجا پاک می‌شن تا هیچ اثری نمونه
            try
            {
                int extra = letters - 1;
                if (txtSearch.IsKeyboardFocusWithin && extra > 0)
                {
                    int caret = txtSearch.CaretIndex;
                    string text = txtSearch.Text;
                    if (caret >= extra && caret <= text.Length)
                    {
                        txtSearch.Text = text.Remove(caret - extra, extra);
                        txtSearch.CaretIndex = caret - extra;
                    }
                }
            }
            catch
            {
            }

            CharacterTheme theme = CharacterThemes.Find(themeId);
            if (theme == null || RankService.IsUnlocked(theme))
            {
                return;
            }
            RankService.SecretUnlock(themeId);
            RefreshAppThemeUi();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                MessageBoxResult answer = DarkMessageBox.Show(
                    Loc.F("تم {0} برات باز شد ✦\n\nهمین الان فعالش کنم؟", Loc.Q(theme.Name)),
                    Loc.T("تم جدید باز شد"), MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes)
                {
                    ThemeManager.SetCharacter(theme.Id, true);
                    RefreshAppThemeUi();
                }
            }), DispatcherPriority.ApplicationIdle);
        }

        // کلیدهای میانبر کتابخانه
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled)
            {
                return;
            }
            if (e.Key == Key.F11 || (e.Key == Key.Escape && isFullScreen))
            {
                e.Handled = true;
                ToggleFullScreen();
                return;
            }
            if (TrackSecretKeys(e))
            {
                e.Handled = true;
                return;
            }
            if (selectedPaths.Count > 0 && !(Keyboard.FocusedElement is TextBox))
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    ClearSelection();
                    return;
                }
                if (e.Key == Key.Delete)
                {
                    e.Handled = true;
                    DeleteSelectedBooks();
                    return;
                }
            }
            string id = ShortcutService.Resolve(e, "lib.");
            if (id == null)
            {
                return;
            }
            ModifierKeys mods = Keyboard.Modifiers;
            if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 && Keyboard.FocusedElement is TextBox)
            {
                return;
            }
            e.Handled = true;
            RunLibraryAction(id);
        }

        private void RunLibraryAction(string id)
        {
            RoutedEventArgs args = new RoutedEventArgs();
            switch (id)
            {
                case "lib.add":
                    btnAddBook_Click(btnAddBook, args);
                    break;
                case "lib.search":
                    txtSearch.Focus();
                    txtSearch.SelectAll();
                    break;
                case "lib.tabAll":
                    TabButton_Click(btnTabAll, args);
                    break;
                case "lib.tabReading":
                    TabButton_Click(btnTabReading, args);
                    break;
                case "lib.tabCompleted":
                    TabButton_Click(btnTabCompleted, args);
                    break;
                case "lib.tabRecent":
                    TabButton_Click(btnTabRecent, args);
                    break;
                case "lib.tabPrivate":
                    TabButton_Click(btnTabPrivate, args);
                    break;
                case "lib.changePin":
                    btnChangePin_Click(btnChangePin, args);
                    break;
                case "lib.theme":
                    btnTheme_Click(btnTheme, args);
                    break;
                case "lib.language":
                    ChangeLanguage(Loc.IsEnglish ? Loc.Fa : Loc.En);
                    break;
                case "lib.maximize":
                    ToggleMaximizeOrExit();
                    break;
                case "lib.minimize":
                    btnMinimize_Click(btnMinimize, args);
                    break;
                case "lib.close":
                    btnClose_Click(btnClose, args);
                    break;
            }
        }

        private void btnChangePin_Click(object sender, RoutedEventArgs e)
        {
            bool hadPin = SettingsService.HasPin();
            if (PinWindow.ChangePin())
            {
                DarkMessageBox.Show(hadPin ? Loc.T("رمز خصوصی با موفقیت تغییر کرد.") : Loc.T("رمز خصوصی ساخته شد."), Loc.T("تغییر رمز"), MessageBoxButton.OK, MessageBoxImage.Asterisk);
            }
        }

        private void cmbSort_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (cmbSort == null)
            {
                return;
            }
            sortMode = Math.Max(0, cmbSort.SelectedIndex);
            if (restoringView)
            {
                return;
            }
            AppSettings.Set("LibrarySort", sortMode.ToString());
            AppSettings.Save();
            if (books == null)
            {
                return;
            }
            ApplyFilterAnimated(false);
        }

        private void btnViewGrid_Click(object sender, RoutedEventArgs e)
        {
            SetViewMode(false);
        }

        private void btnViewList_Click(object sender, RoutedEventArgs e)
        {
            SetViewMode(true);
        }

        private void SetViewMode(bool list)
        {
            if (listView == list)
            {
                return;
            }
            listView = list;
            listBoxBooks.ItemTemplate = list ? (DataTemplate)FindResource("BookRowTemplate") : gridTemplate;
            listBoxBooks.ItemsPanel = list ? (ItemsPanelTemplate)FindResource("ListPanelTemplate") : gridPanel;
            UpdateViewButtons();
            AppSettings.Set("LibraryView", list ? "list" : "grid");
            AppSettings.Save();
            ApplyFilterAnimated(false);
        }

        private bool restoringView = false;

        // نمای کتاب‌ها (شبکه‌ای/لیستی) و مرتب‌سازی که دفعه‌ی قبل انتخاب شده بود رو برمی‌گردونه
        private void LoadViewPreferences()
        {
            restoringView = true;
            try
            {
                int savedSort;
                if (int.TryParse(AppSettings.Get("LibrarySort", "0"), out savedSort) && savedSort >= 0 && savedSort < cmbSort.Items.Count)
                {
                    sortMode = savedSort;
                    cmbSort.SelectedIndex = savedSort;
                }
                int savedFormat;
                if (int.TryParse(AppSettings.Get("LibraryFormat", "0"), out savedFormat) && savedFormat >= 0 && savedFormat < cmbFormat.Items.Count)
                {
                    formatMode = savedFormat;
                    cmbFormat.SelectedIndex = savedFormat;
                }
                if (AppSettings.Get("LibraryView", "grid") == "list")
                {
                    listView = true;
                    listBoxBooks.ItemTemplate = (DataTemplate)FindResource("BookRowTemplate");
                    listBoxBooks.ItemsPanel = (ItemsPanelTemplate)FindResource("ListPanelTemplate");
                }
            }
            finally
            {
                restoringView = false;
            }
        }

        private void UpdateViewButtons()
        {
            ApplyViewButtonState(btnViewGrid, !listView);
            ApplyViewButtonState(btnViewList, listView);
        }

        private static void ApplyViewButtonState(Button button, bool active)
        {
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                button.SetResourceReference(Control.ForegroundProperty, "AccentColor");
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.SetResourceReference(Control.ForegroundProperty, "TextMuted");
            }
        }

        private void Stat_Click(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            if (fe == null || fe.Tag == null)
            {
                return;
            }
            currentTab = fe.Tag.ToString();
            UpdateTabStyles();
            ApplyFilterAnimated(false);
        }

        private void UpdateStats()
        {
            if (books == null || txtStatTotal == null)
            {
                return;
            }
            List<Book> visible = books.Where((Book b) => !b.IsPrivate).ToList();
            txtStatTotal.Text = visible.Count.ToString();
            txtStatReading.Text = visible.Count((Book b) => b.IsInProgress).ToString();
            txtStatDone.Text = visible.Count((Book b) => b.IsCompleted).ToString();
            txtStatFav.Text = visible.Count((Book b) => b.IsFavorite).ToString();
        }

        private List<Book> SortBooks(List<Book> list)
        {
            switch (sortMode)
            {
                case 1:
                    return list.OrderByDescending((Book b) => b.DateAdded ?? "").ToList();
                case 2:
                    return list.OrderByDescending((Book b) => b.LastOpenedDate ?? "").ToList();
                case 3:
                    return list.OrderBy((Book b) => b.DisplayTitle ?? "", NaturalStringComparer.Instance).ToList();
                case 4:
                    return list.OrderByDescending((Book b) => b.ProgressPercent).ToList();
                default:
                    return list;
            }
        }

        private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            MenuItem tagItem = sender as MenuItem;
            Book book = (tagItem != null) ? (tagItem.Tag as Book) : null;
            if (book != null)
            {
                LibraryService.ToggleFavorite(book.FilePath);
                LoadLibrary();
            }
        }

        private DispatcherTimer searchDebounceTimer;

        private void txtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (searchDebounceTimer == null)
            {
                searchDebounceTimer = new DispatcherTimer();
                searchDebounceTimer.Interval = TimeSpan.FromMilliseconds(150);
                searchDebounceTimer.Tick += (object s, EventArgs ev) =>
                {
                    searchDebounceTimer.Stop();
                    if (!isWindowClosed)
                    {
                        ApplyFilter();
                    }
                };
            }
            searchDebounceTimer.Stop();
            searchDebounceTimer.Start();
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && sender != sidebarPanel)
            {
                ToggleMaximizeOrExit();
                return;
            }
            if (WindowState == WindowState.Maximized)
            {
                return;
            }
            DragMove();
        }

        private bool isFullScreen = false;
        private WindowState stateBeforeFullScreen = WindowState.Normal;

        // F11: کل صفحه (کل مانیتور، روی نوار وظیفه هم). ظاهر برنامه همون می‌مونه؛ فقط پنجره بزرگ می‌شه
        private void ToggleFullScreen()
        {
            if (isFullScreen)
            {
                isFullScreen = false;
                ResizeMode = ResizeMode.CanResizeWithGrip;
                WindowMax.SetState(this, WindowState.Normal);
                WindowMax.SetState(this, stateBeforeFullScreen);
            }
            else
            {
                stateBeforeFullScreen = (WindowState == WindowState.Minimized) ? WindowState.Normal : WindowState;
                isFullScreen = true;
                ResizeMode = ResizeMode.NoResize;
                WindowMax.SetState(this, WindowState.Normal);
                WindowMax.SetState(this, WindowState.Maximized);
            }
        }

        // دکمه‌ی بزرگ‌نمایی و دابل‌کلیک: توی کل صفحه فقط از کل صفحه خارج می‌شه
        private void ToggleMaximizeOrExit()
        {
            if (isFullScreen)
            {
                ToggleFullScreen();
                return;
            }
            WindowMax.Toggle(this);
        }

        private void btnMaximize_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximizeOrExit();
        }

        private void btnTheme_Click(object sender, RoutedEventArgs e)
        {
            // فقط ظاهر خود برنامه عوض می‌شه؛ تم خوانش هر کتاب مستقل خودش می‌مونه
            ThemeManager.Apply(ThemeManager.IsLight ? "dark" : "light");
            RefreshAppThemeUi();
        }

        private void RefreshAppThemeUi()
        {
            icoTheme.Data = (Geometry)FindResource(ThemeManager.IsLight ? "IcoMoon" : "IcoSun");
            btnTheme.ToolTip = Loc.T(ThemeManager.IsLight ? "حالت تیره" : "حالت روشن");
            UpdateTabStyles();
            if (txtThemeCount != null)
            {
                txtThemeCount.Text = RankService.UnlockedCount() + "/" + CharacterThemes.VisibleCount();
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

        private bool isAddingBooks = false;

        private DispatcherTimer toastTimer;

        private DispatcherTimer dropWatchdog;

        private int lastDragOverTick;

        private bool dropOverlayVisible;

        private void btnAddBook_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog
            {
                Filter = Loc.T("کتاب‌ها (EPUB، PDF، TXT، Markdown، DOCX، CBZ، ZIP)") + "|" + BookConverter.DialogPatterns,
                Title = Loc.T("انتخاب فایل کتاب"),
                Multiselect = true
            };
            if (ofd.ShowDialog() != true)
            {
                return;
            }
            AddEpubFiles(ofd.FileNames);
        }

        // ---------- کشیدن و رها کردن فایل ----------

        private static bool IsEpubFile(string path)
        {
            return !string.IsNullOrEmpty(path) && (string.Equals(Path.GetExtension(path), ".epub", StringComparison.OrdinalIgnoreCase) || BookConverter.IsConvertible(path));
        }

        private static bool HasDroppableFiles(DragEventArgs e)
        {
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    return false;
                }
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null)
                {
                    return false;
                }
                foreach (string p in paths)
                {
                    if (IsEpubFile(p) || Directory.Exists(p))
                    {
                        return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private void Window_PreviewDragOver(object sender, DragEventArgs e)
        {
            // کشیدن متن (مثلاً داخل کادر جستجو) رو دست نمی‌زنیم
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }
            e.Handled = true;
            if (!HasDroppableFiles(e))
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            e.Effects = DragDropEffects.Copy;
            lastDragOverTick = Environment.TickCount;
            SetDropOverlay(true);
        }

        private void Window_PreviewDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                return;
            }
            e.Handled = true;
            SetDropOverlay(false);
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0)
            {
                return;
            }
            // کار اصلی رو از داخل رویداد drop بیرون می‌بریم تا Explorer قفل نشه
            Dispatcher.BeginInvoke(new Action(() => AddEpubFiles(paths)), DispatcherPriority.Background);
        }

        // پوشش «رها کن» تا وقتی کشیدن ادامه داره دیده می‌شه؛ اگه کشیدن تموم یا لغو بشه خودش بسته می‌شه
        private void SetDropOverlay(bool on)
        {
            if (on)
            {
                if (dropWatchdog == null)
                {
                    dropWatchdog = new DispatcherTimer();
                    dropWatchdog.Interval = TimeSpan.FromMilliseconds(120);
                    dropWatchdog.Tick += (object s, EventArgs ev) =>
                    {
                        if (Environment.TickCount - lastDragOverTick > 350)
                        {
                            SetDropOverlay(false);
                        }
                    };
                }
                if (!dropOverlayVisible)
                {
                    dropOverlayVisible = true;
                    dropOverlay.Visibility = Visibility.Visible;
                    dropOverlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, new Duration(TimeSpan.FromMilliseconds(150))));
                    dropWatchdog.Start();
                }
            }
            else
            {
                if (dropWatchdog != null)
                {
                    dropWatchdog.Stop();
                }
                dropOverlayVisible = false;
                dropOverlay.BeginAnimation(UIElement.OpacityProperty, null);
                dropOverlay.Visibility = Visibility.Collapsed;
            }
        }

        // ---------- افزودن چند کتاب ----------

        // فایل‌ها و پوشه‌ها رو به لیست فایل‌های کتاب تبدیل می‌کنه (پوشه‌ها با زیرپوشه‌هاشون)
        private static List<string> CollectEpubPaths(IEnumerable<string> inputs, out int ignored)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ignored = 0;
            foreach (string p in inputs)
            {
                if (string.IsNullOrWhiteSpace(p))
                {
                    continue;
                }
                try
                {
                    if (Directory.Exists(p))
                    {
                        foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories))
                        {
                            if (IsEpubFile(f) && !BookConverter.IsPlainZip(f) && seen.Add(f))
                            {
                                result.Add(f);
                            }
                        }
                    }
                    else if (File.Exists(p) && IsEpubFile(p))
                    {
                        if (seen.Add(p))
                        {
                            result.Add(p);
                        }
                    }
                    else
                    {
                        ignored++;
                    }
                }
                catch
                {
                    ignored++;
                }
            }
            result.Sort((string x, string y) => NaturalStringComparer.Instance.Compare(Path.GetFileName(x), Path.GetFileName(y)));
            return result;
        }

        // خوندن EPUB و ساختن Book؛ روی نخ پس‌زمینه اجرا می‌شه تا برنامه قفل نکنه
        private static Book ImportEpub(string path)
        {
            EpubBook epub = NativeBooks.ImportInfo(path);
            if (!string.IsNullOrEmpty(epub.ExtractPath))
            {
                try
                {
                    Directory.Delete(epub.ExtractPath, true);
                }
                catch
                {
                }
            }
            Book book = new Book();
            book.Id = Guid.NewGuid().ToString("N");
            book.Title = epub.Title;
            book.FilePath = path;
            book.CoverImagePath = epub.CoverImagePath;
            book.TotalChapters = epub.Chapters.Count;
            book.LastChapterIndex = 0;
            book.DateAdded = DateTime.Now.ToString("yyyy-MM-dd");
            return book;
        }

        private async void AddEpubFiles(IEnumerable<string> inputs, string targetCollection = null)
        {
            if (isAddingBooks)
            {
                ShowToast(Loc.T("افزودن قبلی هنوز در حال انجامه…"), 2200);
                return;
            }
            int ignored;
            List<string> files = CollectEpubPaths(inputs, out ignored);
            LibraryService.LogOpen("[Add] inputs=" + string.Join(" ; ", inputs ?? new string[0]) + " | files=" + files.Count + " | ignored=" + ignored);
            if (files.Count == 0)
            {
                if (ignored == 0)
                {
                    DarkMessageBox.Show(Loc.T("فایل قابل افزودنی پیدا نشد."), Loc.T("افزودن کتاب"), MessageBoxButton.OK, MessageBoxImage.Asterisk);
                }
                if (ignored > 0)
                {
                    DarkMessageBox.Show(Loc.T("فقط فایل‌های کتاب، PDF، TXT، Markdown، DOCX و CBZ (یا پوشه‌ی حاوی اون‌ها) قابل افزودن هستن."), Loc.T("افزودن کتاب"), MessageBoxButton.OK, MessageBoxImage.Asterisk);
                }
                return;
            }

            isAddingBooks = true;
            int added = 0;
            int duplicates = 0;
            List<string> failed = new List<string>();
            string lastError = null;
            try
            {
                HashSet<string> existing = new HashSet<string>(books.Select((Book x) => x.FilePath ?? ""), StringComparer.OrdinalIgnoreCase);
                List<string> toImport = new List<string>();
                foreach (string f in files)
                {
                    // فایل TXT/Markdown/DOCX با EPUBِ تبدیل‌شده‌ش وارد کتابخونه می‌شه؛ برای تشخیص تکراری همون مسیر چک می‌شه
                    string libPath = f;
                    if (existing.Contains(libPath))
                    {
                        if (!string.IsNullOrEmpty(targetCollection))
                        {
                            // کتابی که از قبل توی کتابخونه بود فقط به مجموعه منتقل می‌شه
                            LibraryService.SetCollection(libPath, targetCollection);
                            added++;
                        }
                        else
                        {
                            duplicates++;
                        }
                    }
                    else
                    {
                        toImport.Add(f);
                    }
                }
                // خوندن اطلاعات کتاب‌ها موازی (۳ تا همزمان)؛ ثبت توی کتابخونه پشت‌سرهم و به ترتیب
                System.Threading.SemaphoreSlim importGate = new System.Threading.SemaphoreSlim(3);
                List<Task<Book>> importJobs = new List<Task<Book>>();
                foreach (string importPath in toImport)
                {
                    string pathCopy = importPath;
                    importJobs.Add(Task.Run(async () =>
                    {
                        await importGate.WaitAsync();
                        try
                        {
                            return ImportEpub(pathCopy);
                        }
                        finally
                        {
                            importGate.Release();
                        }
                    }));
                }
                for (int i = 0; i < toImport.Count; i++)
                {
                    string path = toImport[i];
                    ShowBusy(Loc.F("در حال افزودن {0} از {1}…", i + 1, toImport.Count), i * 100.0 / toImport.Count);
                    try
                    {
                        Book imported = await importJobs[i];
                        if (!string.IsNullOrEmpty(targetCollection))
                        {
                            imported.CollectionName = targetCollection;
                        }
                        LibraryService.AddOrUpdateBook(imported);
                        added++;
                    }
                    catch (Exception ex)
                    {
                        failed.Add(Path.GetFileName(path));
                        lastError = ex.Message;
                        LibraryService.LogOpen("[Add] FAILED " + path + " : " + ex);
                    }
                }
            }
            finally
            {
                HideBusy();
                isAddingBooks = false;
            }

            if (added > 0)
            {
                if (currentTab != "all" && currentTab != "collections" && currentTab != "status")
                {
                    currentTab = "all";
                    UpdateTabStyles();
                }
                ApplyFilterAnimated(true);
            }
            GenerateMissingPdfCovers();

            LibraryService.LogOpen("[Add] result added=" + added + " duplicates=" + duplicates + " failed=" + failed.Count);
            if (added == 0 && duplicates == 0 && failed.Count == 0)
            {
                DarkMessageBox.Show(Loc.T("هیچ کتابی اضافه نشد."), Loc.T("افزودن کتاب"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return;
            }

            // فقط یک فایل انتخاب شده بود: همون پیام‌های قبلی
            if (files.Count == 1 && ignored == 0)
            {
                if (duplicates == 1)
                {
                    DarkMessageBox.Show(Loc.T("این کتاب از قبل توی کتابخونه هست."), Loc.T("افزودن کتاب"), MessageBoxButton.OK, MessageBoxImage.Asterisk);
                }
                else if (failed.Count == 1)
                {
                    DarkMessageBox.Show(Loc.T("خطا در افزودن کتاب:\n") + lastError, "خطا", MessageBoxButton.OK, MessageBoxImage.Hand);
                }
                else if (added == 1)
                {
                    ShowToast(Loc.T("کتاب اضافه شد"), 2200);
                }
                return;
            }

            if (duplicates == 0 && failed.Count == 0 && ignored == 0)
            {
                ShowToast(Loc.FN("{0} کتاب اضافه شد", added, added), 2500);
                return;
            }

            List<string> lines = new List<string>();
            if (added > 0)
            {
                lines.Add("• " + Loc.FN("{0} کتاب اضافه شد.", added, added));
            }
            if (duplicates > 0)
            {
                lines.Add("• " + Loc.FN("{0} کتاب از قبل توی کتابخونه بود.", duplicates, duplicates));
            }
            if (failed.Count > 0)
            {
                lines.Add("• " + Loc.FN("{0} فایل باز نشد: ", failed.Count, failed.Count) + string.Join(Loc.ListSeparator, failed.Take(5)) + (failed.Count > 5 ? Loc.T(" و …") : ""));
            }
            if (ignored > 0)
            {
                lines.Add("• " + Loc.FN("{0} مورد کتاب قابل‌خواندن نبود و نادیده گرفته شد.", ignored, ignored));
            }
            DarkMessageBox.Show(string.Join("\n", lines), Loc.T("افزودن کتاب"), MessageBoxButton.OK, failed.Count > 0 ? MessageBoxImage.Exclamation : MessageBoxImage.Asterisk);
        }

        private void ShowBusy(string text, double percent)
        {
            if (toastTimer != null)
            {
                toastTimer.Stop();
            }
            txtBusy.Text = Loc.T(text);
            progressBusy.BeginAnimation(RangeBase.ValueProperty, null);
            progressBusy.Visibility = Visibility.Visible;
            progressBusy.Value = percent;
            busyBar.Visibility = Visibility.Visible;
        }

        private void HideBusy()
        {
            progressBusy.BeginAnimation(RangeBase.ValueProperty, null);
            busyBar.Visibility = Visibility.Collapsed;
        }

        private void ShowToast(string text, int milliseconds)
        {
            txtBusy.Text = Loc.T(text);
            progressBusy.Visibility = Visibility.Collapsed;
            busyBar.Visibility = Visibility.Visible;
            if (toastTimer == null)
            {
                toastTimer = new DispatcherTimer();
                toastTimer.Tick += (object s, EventArgs ev) =>
                {
                    toastTimer.Stop();
                    busyBar.Visibility = Visibility.Collapsed;
                };
            }
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromMilliseconds(milliseconds);
            toastTimer.Start();
        }


        private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            LibraryCardItem item = (fe != null) ? (fe.Tag as LibraryCardItem) : null;
            if (item != null)
            {
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                if (!item.IsCollection && item.SingleBook != null && (ctrl || selectMode || selectedPaths.Count > 0))
                {
                    ToggleSelection(item.SingleBook, fe as Border);
                    return;
                }
                if (item.IsCollection)
                {
                    OpenCollection(item.CollectionName);
                }
                else
                {
                    if (AskRestart(item.SingleBook))
                    {
                        OpenSingleBook(item.SingleBook);
                    }
                }
            }
        }

        // انتخاب چندتایی (Ctrl+کلیک): انتخاب کتاب‌ها و حذف گروهی از کتابخونه
        private readonly Dictionary<string, Border> selectedPaths = new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);

        private void ToggleSelection(Book book, Border card)
        {
            if (selectedPaths.ContainsKey(book.FilePath))
            {
                Border old = selectedPaths[book.FilePath];
                if (old != null)
                {
                    old.ClearValue(Border.BorderBrushProperty);
                    old.ClearValue(Border.BorderThicknessProperty);
                }
                selectedPaths.Remove(book.FilePath);
            }
            else
            {
                if (card != null)
                {
                    card.BorderBrush = (Brush)FindResource("AccentColor");
                    card.BorderThickness = new Thickness(3);
                }
                selectedPaths[book.FilePath] = card;
            }
            UpdateSelectionBar();
        }

        private void UpdateSelectionBar()
        {
            selBar.Visibility = (selectMode || selectedPaths.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
            btnSelectMode.Content = Loc.T(selectMode ? "پایان انتخاب" : "انتخاب");
            btnSelAll.Content = Loc.T("انتخاب همه");
            txtSelCount.Text = Loc.FN("{0} کتاب انتخاب شد", selectedPaths.Count, selectedPaths.Count);
            btnSelDelete.Content = Loc.T("حذف از کتابخانه");
            btnSelCancel.Content = Loc.T("لغو");
        }

        private void ClearSelection()
        {
            foreach (KeyValuePair<string, Border> kv in selectedPaths)
            {
                if (kv.Value != null)
                {
                    kv.Value.ClearValue(Border.BorderBrushProperty);
                    kv.Value.ClearValue(Border.BorderThicknessProperty);
                }
            }
            selectedPaths.Clear();
            UpdateSelectionBar();
        }

        private void btnSelCancel_Click(object sender, RoutedEventArgs e)
        {
            selectMode = false;
            ClearSelection();
        }

        private bool selectMode;
        private bool windowClosed;

        private void btnSelectMode_Click(object sender, RoutedEventArgs e)
        {
            selectMode = !selectMode;
            if (!selectMode) { ClearSelection(); } else { UpdateSelectionBar(); }
        }

        private void btnSelAll_Click(object sender, RoutedEventArgs e)
        {
            if (pendingCards == null) { return; }
            foreach (LibraryCardItem it in pendingCards)
            {
                if (!it.IsCollection && it.SingleBook != null && !selectedPaths.ContainsKey(it.SingleBook.FilePath))
                {
                    selectedPaths[it.SingleBook.FilePath] = null;
                }
            }
            ApplySelectionVisual(listBoxBooks);
            UpdateSelectionBar();
        }

        private Border FindCardBorder(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                Border b = c as Border;
                if (b != null && b.Tag is LibraryCardItem) { return b; }
                Border r = FindCardBorder(c);
                if (r != null) { return r; }
            }
            return null;
        }

        private void ApplySelectionVisual(DependencyObject root)
        {
            if (selectedPaths.Count == 0) { return; }
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                Border b = c as Border;
                LibraryCardItem it = (b != null) ? (b.Tag as LibraryCardItem) : null;
                if (it != null && it.SingleBook != null && selectedPaths.ContainsKey(it.SingleBook.FilePath))
                {
                    b.BorderBrush = (Brush)FindResource("AccentColor");
                    b.BorderThickness = new Thickness(3);
                    selectedPaths[it.SingleBook.FilePath] = b;
                }
                else { ApplySelectionVisual(c); }
            }
        }

        private void btnSelDelete_Click(object sender, RoutedEventArgs e)
        {
            DeleteSelectedBooks();
        }

        private void DeleteSelectedBooks()
        {
            if (selectedPaths.Count == 0)
            {
                return;
            }
            int n = selectedPaths.Count;
            MessageBoxResult result = DarkMessageBox.Show(Loc.FN("{0} کتاب از کتابخونه حذف بشه؟\n(خود فایل‌های کتاب پاک نمیشن)", n, n), Loc.T("حذف کتاب"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes)
            {
                return;
            }
            List<string> paths = new List<string>(selectedPaths.Keys);
            selectedPaths.Clear();
            foreach (string p in paths)
            {
                LibraryService.RemoveBook(p);
            }
            LoadLibrary();
            UpdateSelectionBar();
        }

        private void OpenCollection(string collectionName)
        {
            CollectionWindow collectionWindow = new CollectionWindow(collectionName);
            collectionWindow.Closed += (object s, EventArgs args) =>
            {
                if (windowClosed || Dispatcher.HasShutdownStarted) { return; }
                LoadLibrary();
                try
                {
                    if (!windowClosed)
                    {
                        Show();
                        Activate();
                    }
                }
                catch (InvalidOperationException) { }
            };
            collectionWindow.Show();
            Hide();
        }

        // true = ادامه بده و کتاب رو باز کن، false = کاربر با ضربدر/Esc بستش و نباید کتاب باز بشه
        public static bool AskRestart(Book book)
        {
            if (book == null || book.LastChapterIndex <= 0 || LibraryService.WasOpenedThisSession(book.FilePath))
            {
                return true;
            }
            string status = (book.IsCompleted ? Loc.T("این کتاب رو تموم کردی.") : Loc.F("تا بخش {0} از {1} خوندی.", book.LastChapterDisplay, book.TotalChapters));
            MessageBoxResult result = DarkMessageBox.Show(status + Loc.F("\nمی‌خوای از اول بخونیش؟\n\nبله: از اول (پیشرفت صفر میشه)\nخیر: ادامه از بخش {0}", book.LastChapterDisplay), "شروع دوباره؟", MessageBoxButton.YesNo, MessageBoxImage.Question, true);
            if (result == MessageBoxResult.Cancel)
            {
                return false;
            }
            if (result == MessageBoxResult.Yes)
            {
                LibraryService.ResetProgress(book.FilePath);
                book.LastChapterIndex = 0;
                book.LastOpenedDate = "";
            }
            return true;
        }

        // پنجره‌ی خوانش و موتور WebView2 از قبل (وقتی برنامه بیکاره) آماده می‌شن تا باز شدن کتاب فوری باشه
        private MainWindow prewarmedReader;

        private FrameworkElement warmWebView;

        private bool openingBook = false;

        private bool isWindowClosed;
        private static readonly CubicEase CardEntranceEase = CreateCardEntranceEase();
        private static CubicEase CreateCardEntranceEase()
        {
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }
        private bool pdfCoverJobRunning;

        // جلد PDFهایی که ندارن، بی‌سروصدا و بدون باز کردن کتاب ساخته می‌شه
        private async void GenerateMissingPdfCovers()
        {
            if (pdfCoverJobRunning)
            {
                return;
            }
            pdfCoverJobRunning = true;
            try
            {
                bool again = true;
                while (again)
                {
                    again = false;
                    List<Book> todo = LibraryService.LoadBooks().Where((Book b) =>
                        !string.IsNullOrEmpty(b.FilePath)
                        && string.Equals(Path.GetExtension(b.FilePath), ".pdf", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(b.FilePath)
                        && (string.IsNullOrEmpty(b.CoverImagePath) || !File.Exists(b.CoverImagePath))
                        && AppSettings.Get("PdfCoverFail_" + b.Id, "") != "1").ToList();
                    foreach (Book b in todo)
                    {
                        if (isWindowClosed)
                        {
                            return;
                        }
                        string cover = await PdfCoverService.MakeCoverAsync(b.FilePath);
                        if (isWindowClosed)
                        {
                            return;
                        }
                        if (cover == null)
                        {
                            AppSettings.Set("PdfCoverFail_" + b.Id, "1");
                            continue;
                        }
                        LibraryCardItem.InvalidateCover(cover);
                        Book fresh = LibraryService.LoadBooks().Find((Book x) => string.Equals(x.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase));
                        if (fresh != null)
                        {
                            fresh.CoverImagePath = cover;
                            LibraryService.AddOrUpdateBook(fresh);
                            again = true;
                        }
                    }
                    if (again && !isWindowClosed)
                    {
                        LoadLibrary();
                        again = false;
                    }
                }
            }
            catch (Exception ex)
            {
                LibraryService.LogOpen("[Cover] job failed: " + ex.Message);
            }
            finally
            {
                pdfCoverJobRunning = false;
            }
        }

        private async void WarmUpReader()
        {
            Dispatcher.BeginInvoke(new Action(GenerateMissingPdfCovers), DispatcherPriority.ApplicationIdle);
            try
            {
                MainWindow.PreloadFonts();
                PrewarmReaderWindow();
                CoreWebView2Environment env = await MainWindow.GetWebViewEnvironmentAsync();
                if (warmWebView == null)
                {
                    Microsoft.Web.WebView2.Wpf.WebView2 warm = new Microsoft.Web.WebView2.Wpf.WebView2();
                    warm.Width = 1;
                    warm.Height = 1;
                    warm.HorizontalAlignment = HorizontalAlignment.Left;
                    warm.VerticalAlignment = VerticalAlignment.Bottom;
                    warm.IsHitTestVisible = false;
                    warm.Visibility = Visibility.Hidden;
                    Grid.SetColumnSpan(warm, 2);
                    rootGrid.Children.Insert(0, warm);
                    warmWebView = warm;
                    await warm.EnsureCoreWebView2Async(env);
                }
            }
            catch
            {
                // اگه WebView2 نبود یا خطا داد، موقع باز کردن کتاب پیام مناسب نشون داده می‌شه
            }
        }

        private void PrewarmReaderWindow()
        {
            if (prewarmedReader != null)
            {
                return;
            }
            try
            {
                MainWindow warmed = new MainWindow();
                prewarmedReader = warmed;
                // اگه این پنجره‌ی آماده‌شده جایی بسته شد (مثلاً با باز کردن فایل از بیرون)، دیگه نباید برای باز کردن کتاب استفاده بشه
                warmed.Closed += (object s2, EventArgs e2) =>
                {
                    if (ReferenceEquals(prewarmedReader, warmed))
                    {
                        prewarmedReader = null;
                    }
                };
            }
            catch
            {
                prewarmedReader = null;
            }
        }

        // ZIPِ سند: لیست فایل‌های داخلش رو نشون می‌ده؛ فایل انتخاب‌شده بیرون کشیده و به کتابخونه اضافه می‌شه و باز می‌شه
        private async void OpenBundle(Book zipBook)
        {
            if (openingBook)
            {
                return;
            }
            List<ArchiveBundle.Entry> entries;
            try
            {
                entries = ArchiveBundle.List(zipBook.FilePath);
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در باز کردن کتاب:\n") + ex.Message, Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Hand);
                return;
            }
            if (entries.Count == 0)
            {
                DarkMessageBox.Show(Loc.T("این ZIP فایل قابل‌خوندنی نداره."), Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                return;
            }
            ArchiveBundle.Entry pick = ArchiveWindow.Pick(this, zipBook.DisplayTitle, entries);
            if (pick == null)
            {
                return;
            }
            openingBook = true;
            Book target = null;
            try
            {
                ShowBusy(Loc.F("در حال باز کردن «{0}»...", pick.Name), 0.0);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                string zipPath = zipBook.FilePath;
                string entryName = pick.FullName;
                string extracted = await Task.Run(() => ArchiveBundle.Extract(zipPath, entryName));
                target = books.FirstOrDefault((Book x) => string.Equals(x.FilePath, extracted, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    Book imported = await Task.Run(() => ImportEpub(extracted));
                    LibraryService.AddOrUpdateBook(imported);
                    LoadLibrary();
                    target = books.FirstOrDefault((Book x) => string.Equals(x.FilePath, extracted, StringComparison.OrdinalIgnoreCase)) ?? imported;
                }
            }
            catch (Exception ex)
            {
                LibraryService.LogOpen("[Bundle] FAILED " + zipBook.FilePath + " : " + ex);
                DarkMessageBox.Show(Loc.T("خطا در باز کردن کتاب:\n") + ex.Message, Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Hand);
                target = null;
            }
            finally
            {
                HideBusy();
                openingBook = false;
            }
            if (target != null)
            {
                OpenSingleBook(target);
            }
        }

        private async void OpenSingleBook(Book selectedBook)
        {
            if (selectedBook == null || openingBook)
            {
                return;
            }
            if (!File.Exists(selectedBook.FilePath))
            {
                DarkMessageBox.Show(Loc.T("فایل کتاب پیدا نشد. ممکنه جابجا یا حذف شده باشه.\nاین کتاب از کتابخانه حذف می‌شه."), Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Exclamation);
                LibraryService.RemoveBook(selectedBook.FilePath);
                LoadLibrary();
                return;
            }
            if (ArchiveBundle.IsBundle(selectedBook.FilePath))
            {
                OpenBundle(selectedBook);
                return;
            }
            openingBook = true;
            EpubBook preloaded = null;
            try
            {
                LibraryService.LogOpen("[Library] request: " + selectedBook.DisplayTitle + " | " + selectedBook.FilePath);
                ShowBusy(Loc.F("در حال باز کردن «{0}»...", selectedBook.DisplayTitle), 0.0);
                progressBusy.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(0.0, 90.0, new Duration(TimeSpan.FromMilliseconds(1400))) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
                // اول بذار پیام روی صفحه دیده بشه، بعد کار سنگین (باز کردن فایل کتاب) توی پس‌زمینه انجام بشه
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
                string filePath = selectedBook.FilePath;
                preloaded = await Task.Run(() => NativeBooks.Open(filePath));

                LibraryService.MarkAsOpened(selectedBook.FilePath);
                selectedBook.LastOpenedDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                MainWindow readerWindow = prewarmedReader;
                prewarmedReader = null;
                if (readerWindow == null || readerWindow.IsClosedWindow)
                {
                    if (readerWindow != null)
                    {
                        LibraryService.LogOpen("[Library] prewarmed reader was already closed; creating a new one");
                    }
                    readerWindow = new MainWindow();
                }
                if (!readerWindow.OpenBook(selectedBook, preloaded))
                {
                    try { readerWindow.Close(); } catch { }
                    return;
                }
                readerWindow.Closed += (object s, EventArgs args) =>
                {
                    LoadLibrary();
                    Show();
                    Activate();
                    Dispatcher.BeginInvoke(new Action(PrewarmReaderWindow), DispatcherPriority.ApplicationIdle);
                };
                try
                {
                    readerWindow.Show();
                }
                catch (InvalidOperationException)
                {
                    // پنجره وسط کار بسته شده بود؛ یه پنجره‌ی تازه می‌سازیم و دوباره امتحان می‌کنیم
                    LibraryService.LogOpen("[Library] reader window closed before Show; retrying with a new window");
                    readerWindow = new MainWindow();
                    if (!readerWindow.OpenBook(selectedBook, preloaded))
                    {
                        try { readerWindow.Close(); } catch { }
                        return;
                    }
                    readerWindow.Closed += (object s, EventArgs args) =>
                    {
                        LoadLibrary();
                        Show();
                        Activate();
                        Dispatcher.BeginInvoke(new Action(PrewarmReaderWindow), DispatcherPriority.ApplicationIdle);
                    };
                    readerWindow.Show();
                }
                Hide();
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(Loc.T("خطا در باز کردن کتاب:\n") + ex.Message, Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Hand);
            }
            finally
            {
                HideBusy();
                openingBook = false;
            }
        }

        private void BtnMore_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button == null)
            {
                return;
            }
            LibraryCardItem item = button.Tag as LibraryCardItem;
            if (item == null)
            {
                return;
            }
            ContextMenu contextMenu = new ContextMenu();
            if (item.IsCollection)
            {
                MenuItem menuItem = new MenuItem();
                menuItem.Header = Loc.T("باز کردن مجموعه");
                MenuItem openItem = menuItem;
                openItem.Click += (object s, RoutedEventArgs args) =>
                {
                    OpenCollection(item.CollectionName);
                };
                contextMenu.Items.Add(openItem);
            }
            else
            {
                Book book = item.SingleBook;
                string collectionText = Loc.T(string.IsNullOrEmpty(book.CollectionName) ? "افزودن به مجموعه" : "تغییر مجموعه");
                MenuItem menuItem = new MenuItem();
                menuItem.Header = collectionText;
                menuItem.Tag = book;
                MenuItem collectionMenuItem = menuItem;
                collectionMenuItem.Click += AddToCollection_Click;
                contextMenu.Items.Add(collectionMenuItem);
                // وضعیت کتاب: بعداً می‌خونم / در حال خواندن / نگه داشتم / رها کردم / تمام شد
                CollectionRegistry.EnsurePresets();
                MenuItem statusMenu = new MenuItem();
                statusMenu.Header = Loc.T("وضعیت کتاب");
                foreach (string preset in CollectionRegistry.Presets)
                {
                    string presetName = Loc.T(preset);
                    MenuItem st = new MenuItem();
                    st.Header = presetName;
                    st.IsChecked = string.Equals(book.CollectionName, presetName, StringComparison.OrdinalIgnoreCase);
                    st.Click += (object s, RoutedEventArgs args) =>
                    {
                        CollectionRegistry.Add(presetName);
                        LibraryService.SetCollection(book.FilePath, presetName);
                        LoadLibrary();
                    };
                    statusMenu.Items.Add(st);
                }
                if (!string.IsNullOrEmpty(book.CollectionName))
                {
                    statusMenu.Items.Add(new Separator());
                    MenuItem clear = new MenuItem();
                    clear.Header = Loc.T("بدون مجموعه");
                    clear.Click += (object s, RoutedEventArgs args) =>
                    {
                        LibraryService.RemoveFromCollection(book.FilePath);
                        LoadLibrary();
                    };
                    statusMenu.Items.Add(clear);
                }
                contextMenu.Items.Add(statusMenu);
                MenuItem favItem = new MenuItem();
                favItem.Header = Loc.T(book.IsFavorite ? "حذف از علاقه‌مندی‌ها" : "افزودن به علاقه‌مندی‌ها");
                favItem.Tag = book;
                favItem.Click += ToggleFavorite_Click;
                contextMenu.Items.Add(favItem);
                string privacyText = Loc.T(book.IsPrivate ? "حذف از خصوصی" : "افزودن به خصوصی");
                menuItem = new MenuItem();
                menuItem.Header = privacyText;
                menuItem.Tag = book;
                MenuItem toggleItem = menuItem;
                toggleItem.Click += TogglePrivate_Click;
                contextMenu.Items.Add(toggleItem);
                menuItem = new MenuItem();
                menuItem.Header = Loc.T("حذف از کتابخانه");
                menuItem.Tag = book;
                menuItem.Foreground = (Brush)FindResource("DangerColor");
                MenuItem deleteItem = menuItem;
                deleteItem.Click += DeleteBook_Click;
                contextMenu.Items.Add(deleteItem);
            }
            contextMenu.FlowDirection = Loc.Flow;
            contextMenu.PlacementTarget = button;
            contextMenu.IsOpen = true;
            e.Handled = true;
        }

        private void AddToCollection_Click(object sender, RoutedEventArgs e)
        {
            MenuItem tagItem = sender as MenuItem;
            Book book = (tagItem != null) ? (tagItem.Tag as Book) : null;
            if (book != null)
            {
                List<string> existingNames = LibraryService.GetAllCollectionNames();
                string chosen = CollectionPickerWindow.PickCollection(existingNames);
                if (chosen != null)
                {
                    LibraryService.SetCollection(book.FilePath, chosen);
                    LoadLibrary();
                }
            }
        }

        private void TogglePrivate_Click(object sender, RoutedEventArgs e)
        {
            MenuItem tagItem = sender as MenuItem;
            Book book = (tagItem != null) ? (tagItem.Tag as Book) : null;
            if (book != null)
            {
                LibraryService.TogglePrivate(book.FilePath);
                LoadLibrary();
            }
        }

        private void DeleteBook_Click(object sender, RoutedEventArgs e)
        {
            MenuItem tagItem = sender as MenuItem;
            Book bookToDelete = (tagItem != null) ? (tagItem.Tag as Book) : null;
            if (bookToDelete != null)
            {
                MessageBoxResult result = DarkMessageBox.Show(Loc.F("آیا مطمئنید می‌خواید «{0}» رو از کتابخانه حذف کنید؟\n(خود فایل کتاب پاک نمیشه)", bookToDelete.DisplayTitle), "حذف کتاب", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result == MessageBoxResult.Yes)
                {
                    LibraryService.RemoveBook(bookToDelete.FilePath);
                    LoadLibrary();
                }
            }
        }
    }
}