using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Linq;

namespace PeekieViewer.Previewers;

internal sealed class DocumentPreviewer : IPreviewController
{
    private const int MaxTextBytes = 256 * 1024;
    private const int MaxGridRows = 500;
    private const int MaxGridCols = 40;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".jsonc", ".jsonl", ".ndjson",
        ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".env", ".log",
        ".cs", ".csproj", ".sln", ".xaml", ".py", ".pyi", ".js", ".jsx", ".ts", ".tsx",
        ".html", ".htm", ".css", ".scss", ".sql", ".sh", ".bash", ".ps1", ".bat", ".cmd",
        ".c", ".cpp", ".h", ".hpp", ".rs", ".go", ".java", ".kt", ".rb", ".php",
        ".ipynb", ".manifest", ".gitignore", ".gitattributes", ".editorconfig", ".setting", ".fcpxml", ".cube"
    };

    private TextBox? _textBox;

    public UIElement View { get; }
    public string MetadataBadge { get; }
    public string ExtraHint { get; } = string.Empty;
    public bool HandlesUpDownScroll { get; }

    public DocumentPreviewer(string path)
    {
        if (Directory.Exists(path))
        {
            MetadataBadge = "Folder";
            HandlesUpDownScroll = true;
            View = BuildFolderCard(path);
            return;
        }

        var fi = new FileInfo(path);
        string ext = fi.Extension.ToLowerInvariant();
        string extUpper = string.IsNullOrEmpty(ext) ? "FILE" : ext.TrimStart('.').ToUpperInvariant();
        MetadataBadge = $"{extUpper} · {PreviewHelpers.FormatBytes(fi.Length)}";

        try
        {
            switch (ext)
            {
                case ".csv":
                case ".tsv":
                    HandlesUpDownScroll = true;
                    View = BuildCsvGrid(path, ext == ".tsv" ? '\t' : ',', out string csvMeta);
                    MetadataBadge = $"{extUpper} · {csvMeta} · {PreviewHelpers.FormatBytes(fi.Length)}";
                    return;

                case ".xlsx":
                    HandlesUpDownScroll = true;
                    View = BuildXlsxView(path, out string xlsxMeta);
                    MetadataBadge = $"XLSX · {xlsxMeta} · {PreviewHelpers.FormatBytes(fi.Length)}";
                    return;

                case ".docx":
                    HandlesUpDownScroll = true;
                    ExtraHint = "Alt+Z wrap";
                    View = BuildDocxView(path);
                    return;

                case ".pptx":
                    HandlesUpDownScroll = true;
                    View = BuildPptxView(path, out string pptxMeta);
                    MetadataBadge = $"PPTX · {pptxMeta} · {PreviewHelpers.FormatBytes(fi.Length)}";
                    return;

                case ".zip":
                    HandlesUpDownScroll = true;
                    View = BuildZipView(path, out string zipMeta);
                    MetadataBadge = $"ZIP · {zipMeta} · {PreviewHelpers.FormatBytes(fi.Length)}";
                    return;

                case ".ttf":
                case ".otf":
                    HandlesUpDownScroll = true;
                    View = BuildFontView(path, out string fontMeta);
                    MetadataBadge = $"{extUpper} · {fontMeta} · {PreviewHelpers.FormatBytes(fi.Length)}";
                    return;
            }

            if (TextExtensions.Contains(ext) || IsLikelyTextFile(path, fi.Length))
            {
                HandlesUpDownScroll = true;
                ExtraHint = "Alt+Z toggle word wrap";
                View = BuildTextView(path, ext, fi.Length);
                return;
            }
        }
        catch (Exception ex)
        {
            HandlesUpDownScroll = false;
            View = BuildGenericInfoCard(fi, $"Preview unavailable ({ex.Message}).");
            return;
        }

        HandlesUpDownScroll = false;
        View = BuildGenericInfoCard(fi, "Binary or unsupported inline format.");
    }

    private UIElement BuildTextView(string path, string ext, long fileLength)
    {
        byte[] raw = ReadPrefixBytes(path, MaxTextBytes, out bool truncated);
        string text = DecodeText(raw);

        if (ext == ".json" && !truncated && raw.Length < 200 * 1024)
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                text = JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
            }
            catch
            {
                // Keep raw text if JSON is non-standard.
            }
        }
        else if (ext == ".ipynb" && !truncated)
        {
            text = TryFormatNotebook(text);
        }

        if (truncated)
        {
            text += $"\n\n--- Truncated at {PreviewHelpers.FormatBytes(MaxTextBytes)} of {PreviewHelpers.FormatBytes(fileLength)} ---";
        }

        _textBox = CreateDarkCodeTextBox(text, wrap: ext is ".md" or ".markdown" or ".txt" or ".log");
        return _textBox;
    }

    private UIElement BuildDocxView(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null)
        {
            return BuildGenericInfoCard(new FileInfo(path), "No document.xml found in DOCX.");
        }

        using var stream = entry.Open();
        var xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var sb = new StringBuilder();
        foreach (var para in xdoc.Descendants(w + "p"))
        {
            var line = new StringBuilder();
            foreach (var node in para.Descendants())
            {
                if (node.Name == w + "t") line.Append(node.Value);
                else if (node.Name == w + "tab") line.Append('\t');
                else if (node.Name == w + "br") line.AppendLine();
            }
            sb.AppendLine(line.ToString());
            if (sb.Length >= 200_000)
            {
                sb.AppendLine("\n--- Truncated preview at 200 KB ---");
                break;
            }
        }

        _textBox = CreateDarkCodeTextBox(sb.ToString().TrimEnd(), wrap: true, mono: false);
        return _textBox;
    }

    private UIElement BuildPptxView(string path, out string slideMeta)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        var slideRegex = new Regex(@"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
        var slides = zip.Entries
            .Select(e => (Entry: e, Match: slideRegex.Match(e.FullName)))
            .Where(x => x.Match.Success)
            .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
            .ToList();

        slideMeta = $"{slides.Count} {(slides.Count == 1 ? "slide" : "slides")}";
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";

        var panel = new StackPanel { Margin = new Thickness(20, 14, 20, 56) };
        foreach (var (entry, match) in slides)
        {
            using var stream = entry.Open();
            var xdoc = XDocument.Load(stream);
            var lines = xdoc.Descendants(a + "t")
                .Select(t => t.Value.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 10),
            };
            var cardStack = new StackPanel();
            cardStack.Children.Add(new TextBlock
            {
                Text = $"Slide {match.Groups[1].Value}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(102, 174, 255)),
                Margin = new Thickness(0, 0, 0, 6),
            });
            cardStack.Children.Add(new TextBlock
            {
                Text = lines.Count > 0 ? string.Join("\n", lines) : "(No text on slide)",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(234, 240, 249)),
                TextWrapping = TextWrapping.Wrap,
            });
            card.Child = cardStack;
            panel.Children.Add(card);
        }

        if (slides.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "No slides found inside PPTX.",
                Foreground = new SolidColorBrush(Color.FromRgb(196, 208, 227)),
                FontSize = 13.5,
            });
        }

        return new ScrollViewer
        {
            Content = panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private UIElement BuildCsvGrid(string path, char delimiter, out string csvMeta)
    {
        var table = new DataTable();
        int rowCount = 0;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        List<string>? headers = null;
        while (!reader.EndOfStream && rowCount <= MaxGridRows)
        {
            string? line = reader.ReadLine();
            if (line == null) break;
            var cells = ParseDelimitedLine(line, delimiter);
            if (headers == null)
            {
                headers = cells;
                int colTotal = Math.Min(MaxGridCols, Math.Max(1, headers.Count));
                for (int c = 0; c < colTotal; c++)
                {
                    string colName = string.IsNullOrWhiteSpace(headers[c]) ? $"Col {c + 1}" : headers[c];
                    while (table.Columns.Contains(colName)) colName += "_";
                    table.Columns.Add(colName, typeof(string));
                }
                continue;
            }

            while (cells.Count > table.Columns.Count && table.Columns.Count < MaxGridCols)
            {
                table.Columns.Add($"Col {table.Columns.Count + 1}", typeof(string));
            }

            var row = table.NewRow();
            for (int c = 0; c < table.Columns.Count && c < cells.Count; c++)
            {
                row[c] = cells[c];
            }
            table.Rows.Add(row);
            rowCount++;
        }

        csvMeta = $"{rowCount}{(rowCount >= MaxGridRows ? "+" : "")} rows · {table.Columns.Count} cols";
        return CreateDarkDataGrid(table);
    }

    private UIElement BuildXlsxView(string path, out string xlsxMeta)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        var sharedStrings = ReadSharedStrings(zip);
        var sheets = ResolveXlsxSheets(zip);
        xlsxMeta = $"{sheets.Count} {(sheets.Count == 1 ? "sheet" : "sheets")}";

        if (sheets.Count == 0)
        {
            return BuildGenericInfoCard(new FileInfo(path), "No worksheets found in XLSX.");
        }

        var container = new Grid();
        container.RowDefinitions.Add(new RowDefinition { Height = sheets.Count > 1 ? GridLength.Auto : new GridLength(0) });
        container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var gridHost = new ContentControl();
        Grid.SetRow(gridHost, 1);

        void ShowSheet(int idx)
        {
            var dt = LoadXlsxSheet(path, sheets[idx].EntryPath, sharedStrings);
            gridHost.Content = CreateDarkDataGrid(dt);
        }

        if (sheets.Count > 1)
        {
            var tabBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(14, 8, 14, 4),
            };
            var btnStyle = Application.Current.TryFindResource("GlassButtonStyle") as Style;
            for (int i = 0; i < sheets.Count; i++)
            {
                int captured = i;
                var btn = new Button
                {
                    Content = sheets[i].Name,
                    Style = btnStyle,
                    Margin = new Thickness(0, 0, 6, 0),
                };
                btn.Click += (_, _) => ShowSheet(captured);
                tabBar.Children.Add(btn);
            }
            Grid.SetRow(tabBar, 0);
            container.Children.Add(tabBar);
        }

        container.Children.Add(gridHost);
        ShowSheet(0);
        return container;
    }

    private static DataTable LoadXlsxSheet(string path, string entryPath, List<string> sharedStrings)
    {
        var dt = new DataTable();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
        var entry = zip.GetEntry(entryPath);
        if (entry == null) return dt;

        using var stream = entry.Open();
        var xdoc = XDocument.Load(stream);
        XNamespace ns = xdoc.Root?.Name.Namespace ?? XNamespace.None;

        var rows = new List<List<string>>();
        int maxCol = 0;

        foreach (var rowEl in xdoc.Descendants(ns + "row"))
        {
            if (rows.Count >= MaxGridRows) break;
            var rowCells = new List<string>();
            foreach (var cell in rowEl.Elements(ns + "c"))
            {
                string? cellRef = cell.Attribute("r")?.Value;
                int colIdx = cellRef != null ? ColumnRefToIndex(cellRef) : rowCells.Count;
                if (colIdx >= MaxGridCols) continue;
                while (rowCells.Count <= colIdx) rowCells.Add(string.Empty);

                string type = cell.Attribute("t")?.Value ?? string.Empty;
                string value = string.Empty;
                if (type == "s")
                {
                    string? idxStr = cell.Element(ns + "v")?.Value;
                    if (int.TryParse(idxStr, out int sIdx) && sIdx >= 0 && sIdx < sharedStrings.Count)
                    {
                        value = sharedStrings[sIdx];
                    }
                }
                else if (type == "inlineStr")
                {
                    value = string.Concat(cell.Descendants(ns + "t").Select(t => t.Value));
                }
                else
                {
                    value = cell.Element(ns + "v")?.Value ?? string.Empty;
                }

                rowCells[colIdx] = value;
                if (colIdx + 1 > maxCol) maxCol = colIdx + 1;
            }
            rows.Add(rowCells);
        }

        int colCount = Math.Min(MaxGridCols, Math.Max(1, maxCol));
        for (int c = 0; c < colCount; c++)
        {
            string header = rows.Count > 0 && c < rows[0].Count && !string.IsNullOrWhiteSpace(rows[0][c])
                ? rows[0][c]
                : IndexToColumnName(c);
            while (dt.Columns.Contains(header)) header += "_";
            dt.Columns.Add(header, typeof(string));
        }

        for (int r = 1; r < rows.Count; r++)
        {
            var dr = dt.NewRow();
            for (int c = 0; c < colCount && c < rows[r].Count; c++)
            {
                dr[c] = rows[r][c];
            }
            dt.Rows.Add(dr);
        }

        return dt;
    }

    private UIElement BuildZipView(string path, out string zipMeta)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        long totalUncompressed = 0;
        var rows = new List<ZipEntryRow>();
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            totalUncompressed += entry.Length;
            if (rows.Count < 1500)
            {
                rows.Add(new ZipEntryRow
                {
                    Name = entry.FullName,
                    Size = entry.FullName.EndsWith("/") ? "Folder" : PreviewHelpers.FormatBytes(entry.Length),
                    Packed = entry.FullName.EndsWith("/") ? "—" : PreviewHelpers.FormatBytes(entry.CompressedLength),
                });
            }
        }

        zipMeta = $"{zip.Entries.Count} items · {PreviewHelpers.FormatBytes(totalUncompressed)}";

        var dt = new DataTable();
        dt.Columns.Add("Path", typeof(string));
        dt.Columns.Add("Size", typeof(string));
        dt.Columns.Add("Packed", typeof(string));
        foreach (var r in rows)
        {
            dt.Rows.Add(r.Name, r.Size, r.Packed);
        }
        return CreateDarkDataGrid(dt);
    }

    private sealed class ZipEntryRow
    {
        public string Name { get; set; } = string.Empty;
        public string Size { get; set; } = string.Empty;
        public string Packed { get; set; } = string.Empty;
    }

    private UIElement BuildFontView(string path, out string fontMeta)
    {
        var gtf = new GlyphTypeface(new Uri(path));
        string family = gtf.FamilyNames.Values.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(path);
        string face = gtf.FaceNames.Values.FirstOrDefault() ?? "Regular";
        fontMeta = $"{family} {face}".Trim();

        string dirUri = Path.GetDirectoryName(path)!.TrimEnd('\\') + "\\";
        var fontFamily = new FontFamily(new Uri(dirUri), $"./#{family}");

        var stack = new StackPanel { Margin = new Thickness(28, 20, 28, 56) };
        stack.Children.Add(new TextBlock
        {
            Text = $"{family} — {face}  ({gtf.GlyphCount} glyphs)",
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(164, 184, 212)),
            Margin = new Thickness(0, 0, 0, 18),
        });

        string sample = "The quick brown fox jumps over the lazy dog 0123456789";
        foreach (double sz in new[] { 14.0, 20.0, 28.0, 40.0, 52.0 })
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"{sz:0}pt   {sample}",
                FontFamily = fontFamily,
                FontSize = sz,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 252)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 10),
            });
        }

        stack.Children.Add(new Border
        {
            Height = 1,
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            Margin = new Thickness(0, 10, 0, 14),
        });

        stack.Children.Add(new TextBlock
        {
            Text = "ABCDEFGHIJKLMNOPQRSTUVWXYZ\nabcdefghijklmnopqrstuvwxyz\n0123456789  !@#$%^&*()_+-=[]{}|;:'\",.<>?/",
            FontFamily = fontFamily,
            FontSize = 22,
            Foreground = new SolidColorBrush(Color.FromRgb(215, 226, 242)),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 32,
        });

        return new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private static UIElement BuildFolderCard(string path)
    {
        var di = new DirectoryInfo(path);
        var entries = new List<string>();
        int totalCount = 0;
        try
        {
            foreach (var fsInfo in di.EnumerateFileSystemInfos())
            {
                totalCount++;
                if (entries.Count < 15)
                {
                    string prefix = fsInfo is DirectoryInfo ? "[Folder]" : "[File]  ";
                    string size = fsInfo is FileInfo f ? $" ({PreviewHelpers.FormatBytes(f.Length)})" : "";
                    entries.Add($"{prefix} {fsInfo.Name}{size}");
                }
            }
        }
        catch
        {
            // Handle inaccessible directories cleanly.
        }

        var stack = new StackPanel { Margin = new Thickness(28, 20, 28, 56), MaxWidth = 680 };
        stack.Children.Add(new TextBlock
        {
            Text = di.Name,
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 252)),
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{totalCount} items  ·  Modified {di.LastWriteTime:yyyy-MM-dd HH:mm}",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(168, 184, 209)),
            Margin = new Thickness(0, 4, 0, 16),
        });

        var listBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 12, 14, 12),
        };
        listBorder.Child = new TextBlock
        {
            Text = entries.Count > 0 ? string.Join("\n", entries) + (totalCount > entries.Count ? $"\n... and {totalCount - entries.Count} more" : "") : "(Empty folder)",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(220, 230, 245)),
            LineHeight = 20,
        };
        stack.Children.Add(listBorder);

        return new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private static UIElement BuildGenericInfoCard(FileInfo fi, string subtitle)
    {
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(32, 26, 32, 26),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 560,
        };
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        string ext = fi.Extension.TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(ext)) ext = "FILE";

        stack.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(44, 102, 174, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 102, 174, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 6, 12, 6),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 14),
            Child = new TextBlock
            {
                Text = ext,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(145, 200, 255)),
            },
        });
        stack.Children.Add(new TextBlock
        {
            Text = fi.Name,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(242, 246, 252)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{PreviewHelpers.FormatBytes(fi.Length)}  ·  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(176, 192, 214)),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 10),
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{subtitle}\nPress Enter to open in default app.",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(152, 168, 192)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });

        card.Child = stack;
        return card;
    }

    private static TextBox CreateDarkCodeTextBox(string text, bool wrap, bool mono = true)
    {
        return new TextBox
        {
            Text = text,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            AcceptsReturn = true,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(230, 238, 248)),
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily(mono ? "Cascadia Mono, Consolas, Courier New" : "Segoe UI Variable Text, Segoe UI"),
            FontSize = mono ? 12.5 : 13.5,
            Padding = new Thickness(20, 14, 20, 56),
            SelectionBrush = new SolidColorBrush(Color.FromArgb(110, 102, 174, 255)),
        };
    }

    private static DataGrid CreateDarkDataGrid(DataTable table)
    {
        var grid = new DataGrid
        {
            ItemsSource = table.DefaultView,
            IsReadOnly = true,
            AutoGenerateColumns = true,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserReorderColumns = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.All,
            HorizontalGridLinesBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            VerticalGridLinesBrush = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            Background = Brushes.Transparent,
            RowBackground = new SolidColorBrush(Color.FromArgb(10, 255, 255, 255)),
            AlternatingRowBackground = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            Foreground = new SolidColorBrush(Color.FromRgb(232, 240, 250)),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Margin = new Thickness(8, 6, 8, 48),
            EnableRowVirtualization = true,
            EnableColumnVirtualization = true,
        };

        var headerStyle = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Color.FromArgb(44, 255, 255, 255))));
        headerStyle.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(242, 246, 252))));
        headerStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        headerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 10, 6)));
        headerStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(30, 255, 255, 255))));
        headerStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
        grid.ColumnHeaderStyle = headerStyle;

        var cellStyle = new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
        cellStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        grid.CellStyle = cellStyle;

        return grid;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry == null) return list;
        using var stream = entry.Open();
        var xdoc = XDocument.Load(stream);
        XNamespace ns = xdoc.Root?.Name.Namespace ?? XNamespace.None;
        foreach (var si in xdoc.Descendants(ns + "si"))
        {
            list.Add(string.Concat(si.Descendants(ns + "t").Select(t => t.Value)));
        }
        return list;
    }

    private static List<(string Name, string EntryPath)> ResolveXlsxSheets(ZipArchive zip)
    {
        var result = new List<(string, string)>();
        var wbEntry = zip.GetEntry("xl/workbook.xml");
        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (wbEntry != null && relsEntry != null)
        {
            using var relsStream = relsEntry.Open();
            var relsDoc = XDocument.Load(relsStream);
            var relMap = relsDoc.Descendants()
                .Where(e => e.Name.LocalName == "Relationship")
                .ToDictionary(
                    e => e.Attribute("Id")?.Value ?? string.Empty,
                    e => e.Attribute("Target")?.Value ?? string.Empty);

            using var wbStream = wbEntry.Open();
            var wbDoc = XDocument.Load(wbStream);
            XNamespace rNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            foreach (var sheetEl in wbDoc.Descendants().Where(e => e.Name.LocalName == "sheet"))
            {
                string name = sheetEl.Attribute("name")?.Value ?? "Sheet";
                string? rId = sheetEl.Attribute(rNs + "id")?.Value;
                if (rId != null && relMap.TryGetValue(rId, out string? target))
                {
                    string clean = target.TrimStart('/');
                    if (!clean.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                    {
                        clean = "xl/" + clean;
                    }
                    result.Add((name, clean));
                }
            }
        }

        if (result.Count == 0)
        {
            foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase)))
            {
                result.Add((Path.GetFileNameWithoutExtension(e.Name), e.FullName));
            }
        }

        return result;
    }

    private static int ColumnRefToIndex(string cellRef)
    {
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (char.IsLetter(ch))
            {
                col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
            }
            else break;
        }
        return Math.Max(0, col - 1);
    }

    private static string IndexToColumnName(int idx)
    {
        string s = string.Empty;
        int n = idx + 1;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            s = (char)('A' + rem) + s;
            n = (n - 1) / 26;
        }
        return s;
    }

    internal static List<string> ParseDelimitedLine(string line, char delimiter)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == '"') inQuotes = true;
                else if (c == delimiter)
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else current.Append(c);
            }
        }
        fields.Add(current.ToString());
        return fields;
    }

    private static bool IsLikelyTextFile(string path, long size)
    {
        if (size == 0) return true;
        if (size > 2 * 1024 * 1024) return false;

        byte[] sample = ReadPrefixBytes(path, 4096, out _);
        return !sample.Contains((byte)0);
    }

    private static byte[] ReadPrefixBytes(string path, int maxBytes, out bool truncated)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long len = fs.Length;
        int toRead = (int)Math.Min(len, maxBytes);
        truncated = len > maxBytes;
        byte[] buf = new byte[toRead];
        int offset = 0;
        while (offset < toRead)
        {
            int r = fs.Read(buf, offset, toRead - offset);
            if (r <= 0) break;
            offset += r;
        }
        return offset == buf.Length ? buf : buf[..offset];
    }

    private static string DecodeText(byte[] raw)
    {
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            return Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            return Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
        if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
        return Encoding.UTF8.GetString(raw);
    }

    private static string TryFormatNotebook(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("cells", out var cells) || cells.ValueKind != JsonValueKind.Array)
            {
                return json;
            }

            var sb = new StringBuilder();
            int idx = 1;
            foreach (var cell in cells.EnumerateArray())
            {
                string type = cell.TryGetProperty("cell_type", out var ct) ? ct.GetString() ?? "cell" : "cell";
                sb.AppendLine($"=== Cell {idx++} [{type}] ===");
                if (cell.TryGetProperty("source", out var src))
                {
                    if (src.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var line in src.EnumerateArray()) sb.Append(line.GetString());
                    }
                    else if (src.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(src.GetString());
                    }
                }
                sb.AppendLine("\n");
            }
            return sb.ToString().TrimEnd();
        }
        catch
        {
            return json;
        }
    }

    public void HandleZoom(int delta) { }

    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Z && (modifiers & ModifierKeys.Alt) != 0 && _textBox != null)
        {
            bool wrap = _textBox.TextWrapping == TextWrapping.Wrap;
            _textBox.TextWrapping = wrap ? TextWrapping.NoWrap : TextWrapping.Wrap;
            _textBox.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            return true;
        }
        return false;
    }

    public void Dispose() { }
}
