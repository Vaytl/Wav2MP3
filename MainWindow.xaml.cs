using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using Wav2MP3.Models;
using Wav2MP3.Services;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace Wav2MP3
{
    public partial class MainWindow : Window
    {
        // Dark title bar via DWM API
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        private readonly ObservableCollection<AudioFileItem> _files = new();
        private CancellationTokenSource? _cts;
        private string? _outputFolder;
        private bool _isConverting;

        // Max parallel conversions = number of CPU cores (optimal for CPU-bound LAME encoding)
        private static readonly int MaxParallelism = Environment.ProcessorCount;

        public MainWindow()
        {
            InitializeComponent();
            EnableDarkTitleBar();
            FileListView.ItemsSource = _files;
        }

        #region Drag and Drop

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (_isConverting) return;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = (string[])e.Data.GetData(DataFormats.FileDrop)!;
                AddPaths(paths);
            }
        }

        #endregion

        #region File Management

        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_isConverting) return;

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "WAV files (*.wav)|*.wav|All files (*.*)|*.*",
                Multiselect = true,
                Title = "Select WAV files"
            };

            if (dialog.ShowDialog() == true)
            {
                AddPaths(dialog.FileNames);
            }
        }

        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_isConverting) return;

            using var dialog = new FolderBrowserDialog
            {
                Description = "Select folder with WAV files",
                UseDescriptionForTitle = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                var wavFiles = Directory.GetFiles(dialog.SelectedPath, "*.wav", SearchOption.AllDirectories);
                AddPaths(wavFiles);
            }
        }

        private void AddPaths(string[] paths)
        {
            foreach (var path in paths)
            {
                if (Directory.Exists(path))
                {
                    // It's a folder — find all WAV files recursively
                    var wavFiles = Directory.GetFiles(path, "*.wav", SearchOption.AllDirectories);
                    foreach (var file in wavFiles)
                    {
                        AddSingleFile(file);
                    }
                }
                else if (File.Exists(path) && path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    AddSingleFile(path);
                }
            }

            UpdateUI();
        }

        private void AddSingleFile(string filePath)
        {
            // Skip duplicates
            if (_files.Any(f => f.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)))
                return;

            var fileInfo = new FileInfo(filePath);
            var duration = WavToMp3Converter.GetDuration(filePath);

            _files.Add(new AudioFileItem
            {
                FileName = fileInfo.Name,
                FilePath = filePath,
                FileSize = WavToMp3Converter.FormatFileSize(fileInfo.Length),
                Duration = duration == TimeSpan.Zero ? "--:--" : duration.ToString(@"mm\:ss"),
                Progress = 0,
                Status = ConversionStatus.Pending
            });
        }

        private void ClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (_isConverting) return;
            _files.Clear();
            UpdateUI();
        }

        private void SelectOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select output folder for MP3 files",
                UseDescriptionForTitle = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _outputFolder = dialog.SelectedPath;
                OutputFolderText.Text = _outputFolder;
            }
        }

        #endregion

        #region Conversion

        private async void Convert_Click(object sender, RoutedEventArgs e)
        {
            if (_isConverting || _files.Count == 0) return;

            var bitRate = GetSelectedBitrate();
            var filesToConvert = _files.Where(f => f.Status != ConversionStatus.Completed).ToList();

            if (filesToConvert.Count == 0)
            {
                MessageBox.Show("All files are already converted!", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _isConverting = true;
            _cts = new CancellationTokenSource();
            SetConvertingUI(true);

            var completedCount = 0;
            var totalCount = filesToConvert.Count;

            // Reset pending files
            foreach (var file in filesToConvert)
            {
                file.Status = ConversionStatus.Pending;
                file.Progress = 0;
            }

            try
            {
                // Use SemaphoreSlim to limit parallelism while keeping UI responsive
                using var semaphore = new SemaphoreSlim(MaxParallelism);
                var tasks = filesToConvert.Select(async file =>
                {
                    await semaphore.WaitAsync(_cts.Token);
                    try
                    {
                        await ConvertSingleFileAsync(file, bitRate, _cts.Token);
                        var done = Interlocked.Increment(ref completedCount);
                        Dispatcher.Invoke(() =>
                        {
                            OverallProgressBar.Value = (double)done / totalCount * 100;
                            OverallProgressText.Text = $"{done} / {totalCount} files";
                        });
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }).ToArray();

                await Task.WhenAll(tasks);

                Dispatcher.Invoke(() =>
                {
                    var failedFiles = filesToConvert.Where(f => f.Status == ConversionStatus.Failed).ToList();
                    var failed = failedFiles.Count;
                    StatusText.Text = failed > 0
                        ? $"Done! {totalCount - failed} converted, {failed} failed."
                        : $"Done! {totalCount} files converted successfully.";

                    if (failed > 0)
                    {
                        var firstErrors = string.Join("\n", failedFiles.Take(5)
                            .Select(f => $"- {f.FileName}: {f.StatusText}"));
                        MessageBox.Show(
                            $"{failed} files failed:\n\n{firstErrors}",
                            "Conversion Errors",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                Dispatcher.Invoke(() => StatusText.Text = "Conversion cancelled.");
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => StatusText.Text = $"Error: {ex.Message}");
            }
            finally
            {
                _isConverting = false;
                _cts?.Dispose();
                _cts = null;
                Dispatcher.Invoke(() => SetConvertingUI(false));
            }
        }

        private async Task ConvertSingleFileAsync(AudioFileItem file, int bitRate, CancellationToken token)
        {
            try
            {
                Dispatcher.Invoke(() => file.Status = ConversionStatus.Converting);

                // Determine output path
                var outputDir = _outputFolder ?? Path.GetDirectoryName(file.FilePath)!;
                var outputFileName = Path.ChangeExtension(Path.GetFileName(file.FilePath), ".mp3");
                var outputPath = Path.Combine(outputDir, outputFileName);

                // Ensure output directory exists
                Directory.CreateDirectory(outputDir);

                var progress = new Progress<double>(pct =>
                {
                    Dispatcher.Invoke(() => file.Progress = pct);
                });

                await WavToMp3Converter.ConvertAsync(file.FilePath, outputPath, bitRate, progress, token);

                Dispatcher.Invoke(() =>
                {
                    file.Progress = 100;
                    file.Status = ConversionStatus.Completed;
                });
            }
            catch (OperationCanceledException)
            {
                Dispatcher.Invoke(() =>
                {
                    file.Status = ConversionStatus.Pending;
                    file.StatusText = "Cancelled";
                    file.Progress = 0;
                });
                throw;
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    file.Status = ConversionStatus.Failed;
                    file.StatusText = $"Error: {ex.Message}";

                    // Show first error details for diagnostics
                    System.Diagnostics.Debug.WriteLine($"Conversion error for {file.FileName}: {ex}");
                });
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
        }

        #endregion

        #region UI Helpers

        private int GetSelectedBitrate()
        {
            if (BitrateComboBox.SelectedItem is System.Windows.Controls.ComboBoxItem item &&
                item.Tag is string tagStr && int.TryParse(tagStr, out var bitrate))
            {
                return bitrate;
            }
            return 320; // Default — must match a valid LAMEPreset value
        }

        private void UpdateUI()
        {
            var hasFiles = _files.Count > 0;
            DropZoneHint.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
            FileListView.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
            ConvertButton.IsEnabled = hasFiles && !_isConverting;
            OverallProgressText.Text = $"0 / {_files.Count} files";
            OverallProgressBar.Value = 0;
            StatusText.Text = hasFiles ? $"{_files.Count} files ready" : "Ready";
        }

        private void SetConvertingUI(bool converting)
        {
            ConvertButton.IsEnabled = !converting;
            CancelButton.IsEnabled = converting;
            if (converting)
            {
                StatusText.Text = $"Converting... ({MaxParallelism} threads)";
            }
        }

        private void EnableDarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).EnsureHandle();
                int value = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
            }
            catch
            {
                // Ignore on older Windows versions that don't support dark title bar
            }
        }

        #endregion
    }
}
