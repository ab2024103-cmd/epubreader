using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Plutonium.Core;

/// <summary>
/// JSON persistence under %APPDATA%\Plutonium (or a caller-supplied root,
/// mainly for tests):
///   settings.json            — preferences + recent files
///   books\‹book-id›.json      — per-book position, highlights, notes,
///                               bookmarks and statistics
/// Book id is a SHA-256 hash of the EPUB identifier when present,
/// otherwise of the full file path.
/// </summary>
public sealed class StorageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _lock = new();

    public string RootDirectory { get; }
    public string BooksDirectory => Path.Combine(RootDirectory, "books");
    public string SettingsPath => Path.Combine(RootDirectory, "settings.json");

    public StorageService(string? rootDirectory = null)
    {
        RootDirectory = rootDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Plutonium");
        Directory.CreateDirectory(BooksDirectory);
    }

    public static string GetBookId(EpubBookData book)
    {
        string keySource = !string.IsNullOrWhiteSpace(book.Identifier)
            ? "id:" + book.Identifier.Trim()
            : "path:" + Path.GetFullPath(book.FilePath).ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(keySource));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // --- settings ------------------------------------------------------------

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string json = File.ReadAllText(SettingsPath);
                    var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (settings is not null)
                    {
                        return settings;
                    }
                }
            }
            catch
            {
                // Corrupt settings file: fall back to defaults rather than crash.
            }
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            WriteJsonAtomic(SettingsPath, settings);
        }
    }

    // --- per-book state --------------------------------------------------------

    public BookState LoadBookState(string bookId, string filePath, string title, string author)
    {
        lock (_lock)
        {
            string path = StatePath(bookId);
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var state = JsonSerializer.Deserialize<BookState>(json, JsonOptions);
                    if (state is not null)
                    {
                        state.FilePath = filePath;
                        if (string.IsNullOrEmpty(state.Title))
                        {
                            state.Title = title;
                        }
                        if (string.IsNullOrEmpty(state.Author))
                        {
                            state.Author = author;
                        }
                        return state;
                    }
                }
            }
            catch
            {
                // Fall through to a fresh state.
            }
            return new BookState
            {
                BookId = bookId,
                FilePath = filePath,
                Title = title,
                Author = author,
                Stats = new ReadingStats { Sessions = 0, LastOpenedUtc = DateTime.UtcNow },
            };
        }
    }

    public void SaveBookState(BookState state)
    {
        if (string.IsNullOrEmpty(state.BookId))
        {
            return;
        }
        lock (_lock)
        {
            Directory.CreateDirectory(BooksDirectory);
            WriteJsonAtomic(StatePath(state.BookId), state);
        }
    }

    /// <summary>Remove all reading data (settings are kept). Used by
    /// "Clear reading data" in the settings panel.</summary>
    public void ClearAllReadingData()
    {
        lock (_lock)
        {
            try
            {
                if (Directory.Exists(BooksDirectory))
                {
                    foreach (string file in Directory.EnumerateFiles(BooksDirectory, "*.json"))
                    {
                        File.Delete(file);
                    }
                }
            }
            catch
            {
                // best effort
            }
        }
    }

    private string StatePath(string bookId) => Path.Combine(BooksDirectory, bookId + ".json");

    private static void WriteJsonAtomic(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        string json = JsonSerializer.Serialize(value, JsonOptions);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        File.Move(tmp, path);
    }
}
