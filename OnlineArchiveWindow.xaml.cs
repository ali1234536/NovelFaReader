using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EpubReader.Services;

namespace EpubReader
{
    public partial class OnlineArchiveWindow : Window
    {
        private readonly Action<string> onBookDownloaded;
        private string currentFormat = "all";
        private OnlineBookItem selectedItem;
        private CancellationTokenSource loadCts;
        private CancellationTokenSource downloadCts;
        private bool isDownloading = false;

        public OnlineArchiveWindow(Action<string> onBookDownloaded)
        {
            InitializeComponent();
            this.onBookDownloaded = onBookDownloaded;
            Loc.Apply(this);

            txtServerUrl.Text = OnlineArchiveService.ServerUrl;
            if (string.IsNullOrWhiteSpace(OnlineArchiveService.ServerUrl))
            {
                serverSettingsBar.Visibility = Visibility.Visible;
                ShowOverlay(Loc.T("برای شروع، آدرس کلودفلر ورکر آرشیو را در کادر بالا وارد و ذخیره کنید."));
            }
            else
            {
                Loaded += async (s, e) => await LoadArchiveAsync();
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void btnClose_Click(object sender, RoutedEventArgs e)
        {
            if (loadCts != null) loadCts.Cancel();
            if (downloadCts != null) downloadCts.Cancel();
            Close();
        }

        private void btnToggleSettings_Click(object sender, RoutedEventArgs e)
        {
            serverSettingsBar.Visibility = serverSettingsBar.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private async void btnSaveServer_Click(object sender, RoutedEventArgs e)
        {
            string url = (txtServerUrl.Text ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(url) || (!url.StartsWith("http://") && !url.StartsWith("https://")))
            {
                DarkMessageBox.Show(Loc.T("لطفاً یک آدرس معتبر (با https://) وارد کنید."), Loc.T("آرشیو آنلاین"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            OnlineArchiveService.ServerUrl = url;
            serverSettingsBar.Visibility = Visibility.Collapsed;
            await LoadArchiveAsync();
        }

        private async void btnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadArchiveAsync();
        }

        private async void txtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await LoadArchiveAsync();
            }
        }

        private async void Filter_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null || btn.Tag == null) return;
            currentFormat = btn.Tag.ToString();

            Style activeStyle = (Style)FindResource("ModernButton");
            Style softStyle = (Style)FindResource("SoftButton");
            btnFilterAll.Style = currentFormat == "all" ? activeStyle : softStyle;
            btnFilterEpub.Style = currentFormat == "epub" ? activeStyle : softStyle;
            btnFilterPdf.Style = currentFormat == "pdf" ? activeStyle : softStyle;

            await LoadArchiveAsync();
        }

        private async Task LoadArchiveAsync()
        {
            if (string.IsNullOrWhiteSpace(OnlineArchiveService.ServerUrl))
            {
                serverSettingsBar.Visibility = Visibility.Visible;
                ShowOverlay(Loc.T("آدرس سرور آرشیو هنوز تنظیم نشده است."));
                return;
            }

            if (loadCts != null) loadCts.Cancel();
            loadCts = new CancellationTokenSource();
            CancellationToken ct = loadCts.Token;

            ShowOverlay(Loc.T("در حال دریافت لیست آرشیو..."));
            itemsPanel.Children.Clear();

            try
            {
                OnlineArchivePage page = await OnlineArchiveService.FetchArchiveAsync(txtSearch.Text, currentFormat, 1, ct);
                if (ct.IsCancellationRequested) return;

                txtTotalCount.Text = "(" + page.Total + ")";
                if (page.Items.Count == 0)
                {
                    ShowOverlay(Loc.T("موردی در آرشیو پیدا نشد."));
                    return;
                }

                statusOverlay.Visibility = Visibility.Collapsed;
                foreach (OnlineBookItem item in page.Items)
                {
                    itemsPanel.Children.Add(BuildItemCard(item));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                ShowOverlay(Loc.T("خطا در اتصال به آرشیو:\n") + ex.Message);
            }
        }

        private Border BuildItemCard(OnlineBookItem item)
        {
            Border card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10),
                Cursor = Cursors.Hand,
                Tag = item
            };
            card.SetResourceReference(Border.BackgroundProperty, "BgCard");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border coverBox = new Border
            {
                Width = 52,
                Height = 74,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true
            };
            coverBox.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            Image img = new Image { Stretch = Stretch.UniformToFill };
            coverBox.Child = img;
            Grid.SetColumn(coverBox, 0);
            grid.Children.Add(coverBox);

            if (!string.IsNullOrEmpty(item.CoverUrl))
            {
                LoadImageAsync(item.CoverUrl, img);
            }

            StackPanel info = new StackPanel
            {
                Margin = new Thickness(14, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock titleTb = new TextBlock
            {
                Text = item.Title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
            info.Children.Add(titleTb);

            TextBlock metaTb = new TextBlock
            {
                Text = string.IsNullOrEmpty(item.MetaLine) ? item.FileName : item.MetaLine,
                FontSize = 11.5,
                Margin = new Thickness(0, 5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            metaTb.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            info.Children.Add(metaTb);

            if (!string.IsNullOrWhiteSpace(item.Genres))
            {
                TextBlock genreTb = new TextBlock
                {
                    Text = item.Genres,
                    FontSize = 11,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                genreTb.SetResourceReference(TextBlock.ForegroundProperty, "AccentColor");
                info.Children.Add(genreTb);
            }

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            Border badge = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            TextBlock badgeTxt = new TextBlock
            {
                Text = item.FormatBadge,
                FontSize = 11,
                FontWeight = FontWeights.Bold
            };
            badgeTxt.SetResourceReference(TextBlock.ForegroundProperty, "AccentColor");
            badge.Child = badgeTxt;
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);

            card.Child = grid;
            card.MouseEnter += (s, e) => card.SetResourceReference(Border.BorderBrushProperty, "AccentColor");
            card.MouseLeave += (s, e) => card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");
            card.MouseLeftButtonUp += (s, e) => SelectItem(item);
            return card;
        }

        private void SelectItem(OnlineBookItem item)
        {
            selectedItem = item;
            txtEmptyDetail.Visibility = Visibility.Collapsed;
            detailPanel.Visibility = Visibility.Visible;

            txtDetailTitle.Text = item.Title;
            txtDetailAuthor.Text = string.IsNullOrWhiteSpace(item.Author) ? "" : item.Author;
            txtDetailAuthor.Visibility = string.IsNullOrWhiteSpace(item.Author) ? Visibility.Collapsed : Visibility.Visible;

            List<string> meta = new List<string>();
            meta.Add(item.FormatBadge);
            if (!string.IsNullOrEmpty(item.FileSizeText)) meta.Add(item.FileSizeText);
            if (!string.IsNullOrEmpty(item.Status)) meta.Add(item.Status);
            if (!string.IsNullOrEmpty(item.Rating)) meta.Add("★ " + item.Rating);
            txtDetailMeta.Text = string.Join("  •  ", meta);

            txtDetailGenres.Text = item.Genres ?? "";
            txtDetailGenres.Visibility = string.IsNullOrWhiteSpace(item.Genres) ? Visibility.Collapsed : Visibility.Visible;

            txtDetailSynopsis.Text = string.IsNullOrWhiteSpace(item.Synopsis)
                ? Loc.T("توضیحاتی برای این اثر ثبت نشده است.")
                : item.Synopsis;

            btnOpenSource.IsEnabled = !string.IsNullOrWhiteSpace(item.SourceUrl);
            btnOpenPost.IsEnabled = !string.IsNullOrWhiteSpace(item.PostUrl);

            imgDetailCover.Source = null;
            if (!string.IsNullOrEmpty(item.CoverUrl))
            {
                LoadImageAsync(item.CoverUrl, imgDetailCover);
            }
        }

        private async void btnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (selectedItem == null || isDownloading) return;

            isDownloading = true;
            btnDownload.IsEnabled = false;
            downloadProgress.Value = 0;
            downloadProgress.Visibility = Visibility.Visible;
            txtDownloadStatus.Visibility = Visibility.Visible;
            txtDownloadStatus.Text = Loc.T("در حال دانلود...");
            downloadCts = new CancellationTokenSource();

            try
            {
                Progress<double> prog = new Progress<double>(pct =>
                {
                    downloadProgress.Value = pct;
                    txtDownloadStatus.Text = string.Format("{0:0}%", pct);
                });

                string localPath = await OnlineArchiveService.DownloadBookAsync(selectedItem, prog, downloadCts.Token);
                txtDownloadStatus.Text = Loc.T("دانلود کامل شد و به کتابخانه اضافه گردید.");
                if (onBookDownloaded != null && File.Exists(localPath))
                {
                    onBookDownloaded(localPath);
                }
            }
            catch (OperationCanceledException)
            {
                txtDownloadStatus.Text = Loc.T("دانلود لغو شد.");
            }
            catch (Exception ex)
            {
                txtDownloadStatus.Text = Loc.T("خطا در دانلود");
                DarkMessageBox.Show(ex.Message, Loc.T("خطا"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                isDownloading = false;
                btnDownload.IsEnabled = true;
            }
        }

        private void btnOpenSource_Click(object sender, RoutedEventArgs e)
        {
            if (selectedItem != null && !string.IsNullOrWhiteSpace(selectedItem.SourceUrl))
            {
                OpenExternalUrl(selectedItem.SourceUrl);
            }
        }

        private void btnOpenPost_Click(object sender, RoutedEventArgs e)
        {
            if (selectedItem != null && !string.IsNullOrWhiteSpace(selectedItem.PostUrl))
            {
                OpenExternalUrl(selectedItem.PostUrl);
            }
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private static async void LoadImageAsync(string url, Image target)
        {
            try
            {
                byte[] data = await OnlineArchiveService.FetchBytesAsync(url, CancellationToken.None);
                if (data == null || data.Length == 0) return;

                BitmapImage bmp = new BitmapImage();
                using (MemoryStream ms = new MemoryStream(data))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }
                target.Source = bmp;
            }
            catch { }
        }

        private void ShowOverlay(string message)
        {
            txtStatusMessage.Text = message;
            statusOverlay.Visibility = Visibility.Visible;
        }
    }
}
