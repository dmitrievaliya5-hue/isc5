using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileIndexer
{
    // --- МОДЕЛЬ ФАЙЛА ---
    public class FileEntry
    {
        public string FullPath { get; set; }
        public string Name { get; set; }
        public string Extension { get; set; }
        public long SizeBytes { get; set; }
        public DateTime Modified { get; set; }
        public string ContentPreview { get; set; }
        public string Category { get; set; }

        public string SizeHuman => $"{SizeBytes / 1024.0:F1} KB";
    }

    public partial class MainWindow : Window
    {
        private List<FileEntry> _allFiles = new List<FileEntry>();
        private List<string> _foldersToScan = new List<string>();
        private DispatcherTimer _searchTimer;
        private string _cacheFile = "index_cache.json";

        public MainWindow()
        {
            InitializeComponent();
            LoadCache(); // Пытаемся загрузить старый индекс при старте
        }

        // 1. Добавление папок
        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog(); // Доступен в .NET 8
            if (dialog.ShowDialog() == true)
            {
                if (!_foldersToScan.Contains(dialog.FolderName))
                {
                    _foldersToScan.Add(dialog.FolderName);
                    StatusText.Text = $"Выбрано папок: {_foldersToScan.Count}";
                }
            }
        }

        // 2. Индексация (Асинхронно, чтобы не вешать окно)
        private async void IndexBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_foldersToScan.Count == 0)
            {
                MessageBox.Show("Сначала добавьте папки!");
                return;
            }

            IndexBtn.IsEnabled = false;
            ProgressBar.IsIndeterminate = true;
            _allFiles.Clear();

            await Task.Run(() =>
            {
                foreach (var folder in _foldersToScan)
                {
                    if (!Directory.Exists(folder)) continue;
                    WalkDirectory(folder);
                }
            });

            ProgressBar.IsIndeterminate = false;
            IndexBtn.IsEnabled = true;
            StatusText.Text = $"Индексация завершена. Найдено файлов: {_allFiles.Count}";

            SaveCache(); // Сохраняем кэш после индексации
            RunSearch(); // Сразу показываем результаты
        }

        // Рекурсивный обход с обработкой ошибок
        private void WalkDirectory(string dir)
        {
            try
            {
                var files = Directory.GetFiles(dir);
                foreach (var file in files)
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > 100 * 1024 * 1024) continue; // Пропускаем файлы > 100MB

                        string ext = fi.Extension.ToLower();
                        string preview = "";

                        // Читаем текст для поиска по содержимому
                        if (IsTextFile(ext) && fi.Length > 0)
                        {
                            using var reader = new StreamReader(file, Encoding.UTF8, true, 4096);
                            char[] buffer = new char[4096];
                            int read = reader.Read(buffer, 0, buffer.Length);
                            preview = new string(buffer, 0, read);
                        }

                        _allFiles.Add(new FileEntry
                        {
                            FullPath = file,
                            Name = fi.Name,
                            Extension = ext,
                            SizeBytes = fi.Length,
                            Modified = fi.LastWriteTime,
                            ContentPreview = preview,
                            Category = GetCategory(ext)
                        });
                    }
                    catch { /* Пропускаем файлы, к которым нет доступа */ }
                }

                var subDirs = Directory.GetDirectories(dir);
                foreach (var subDir in subDirs)
                {
                    WalkDirectory(subDir);
                }
            }
            catch (UnauthorizedAccessException) { /* Нет доступа к папке */ }
            catch (Exception) { /* Другие ошибки */ }
        }

        // 3. Поиск (с задержкой debounce)
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _searchTimer?.Stop();
            _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _searchTimer.Tick += (s, _) => { _searchTimer.Stop(); RunSearch(); };
            _searchTimer.Start();
        }

        private void RunSearch()
        {
            string query = SearchBox.Text.ToLower();
            string extFilter = ExtBox.Text.ToLower();

            var results = _allFiles.Where(f =>
                (string.IsNullOrEmpty(query) || f.Name.ToLower().Contains(query) || f.ContentPreview.ToLower().Contains(query)) &&
                (string.IsNullOrEmpty(extFilter) || f.Extension.Contains(extFilter))
            ).ToList();

            ResultsGrid.ItemsSource = results;
            StatusText.Text = $"Найдено: {results.Count} файлов";
        }

        // 4. Превью файлов
        private void ResultsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            PreviewPanel.Children.Clear();
            if (ResultsGrid.SelectedItem is not FileEntry selectedFile) return;

            try
            {
                if (selectedFile.Category == "Image")
                {
                    var img = new Image();
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(selectedFile.FullPath);
                    bitmap.DecodePixelWidth = 300; // Оптимизация памяти
                    bitmap.EndInit();
                    img.Source = bitmap;
                    img.Stretch = System.Windows.Media.Stretch.Uniform;
                    PreviewPanel.Children.Add(img);
                }
                else if (selectedFile.Category == "Text")
                {
                    var textBox = new TextBox
                    {
                        Text = File.Exists(selectedFile.FullPath) ? File.ReadAllText(selectedFile.FullPath).Substring(0, Math.Min(2000, (int)new FileInfo(selectedFile.FullPath).Length)) : selectedFile.ContentPreview,
                        IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap,
                        MaxHeight = 400
                    };
                    PreviewPanel.Children.Add(textBox);
                }
                else
                {
                    var info = $"Имя: {selectedFile.Name}\nРазмер: {selectedFile.SizeHuman}\nДата: {selectedFile.Modified}\nПуть: {selectedFile.FullPath}";
                    PreviewPanel.Children.Add(new TextBlock { Text = info, TextWrapping = TextWrapping.Wrap });
                }
            }
            catch (Exception ex)
            {
                PreviewPanel.Children.Add(new TextBlock { Text = "Ошибка предпросмотра: " + ex.Message, Foreground = System.Windows.Media.Brushes.Red });
            }
        }

        // --- Вспомогательные методы ---
        private bool IsTextFile(string ext) => new[] { ".txt", ".log", ".md", ".cs", ".json", ".xml", ".csv", ".html" }.Contains(ext);

        private string GetCategory(string ext)
        {
            if (new[] { ".jpg", ".png", ".gif", ".bmp" }.Contains(ext)) return "Image";
            if (new[] { ".mp3", ".wav", ".flac" }.Contains(ext)) return "Audio";
            if (new[] { ".mp4", ".avi", ".mkv" }.Contains(ext)) return "Video";
            if (IsTextFile(ext)) return "Text";
            return "Other";
        }

        // --- Кэширование в JSON ---
        private void SaveCache()
        {
            try
            {
                var json = JsonSerializer.Serialize(_allFiles);
                File.WriteAllText(_cacheFile, json);
            }
            catch { }
        }

        private void LoadCache()
        {
            try
            {
                if (File.Exists(_cacheFile))
                {
                    var json = File.ReadAllText(_cacheFile);
                    _allFiles = JsonSerializer.Deserialize<List<FileEntry>>(json) ?? new List<FileEntry>();
                    StatusText.Text = $"Загружен кэш. Файлов: {_allFiles.Count}";
                    ResultsGrid.ItemsSource = _allFiles;
                }
            }
            catch { }
        }
    }
}