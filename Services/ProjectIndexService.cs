using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.IO;

namespace QwenLocal.Services;

public sealed class ProjectIndexService
{
    private readonly string _dbPath;

    private static readonly HashSet<string> IndexableExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".py", ".js", ".ts", ".tsx", ".jsx",
            ".html", ".css", ".scss",
            ".json", ".xml", ".yaml", ".yml",
            ".md", ".txt", ".log",
            ".ps1", ".bat", ".cmd",
            ".cpp", ".c", ".h", ".hpp",
            ".java", ".kt", ".rs", ".go",
            ".ini", ".toml", ".cfg",
            ".iss", ".spec", ".csproj", ".sln"
        };

    private static readonly HashSet<string> IgnoredFolders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".idea", ".vscode",
            "bin", "obj", "node_modules", "__pycache__",
            ".pytest_cache", ".ruff_cache", ".mypy_cache",
            ".cache", "build", "dist", "coverage"
        };

    public ProjectIndexService(string projectPath)
    {
        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QwenLocal",
            "Indexes");

        Directory.CreateDirectory(dataDir);

        var projectId = ComputeStableId(projectPath);
        _dbPath = Path.Combine(dataDir, $"{projectId}.db");

        InitializeDatabase();
    }

    private static string ComputeStableId(string value)
    {
        var bytes = SHA256.HashData(
            Encoding.UTF8.GetBytes(value.ToLowerInvariant()));

        return Convert.ToHexString(bytes)[..16];
    }

    private void InitializeDatabase()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
        PRAGMA journal_mode = WAL;
        PRAGMA synchronous = NORMAL;

        CREATE TABLE IF NOT EXISTS files (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            path TEXT NOT NULL UNIQUE,
            modified_utc TEXT NOT NULL,
            size_bytes INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS chunks (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            file_path TEXT NOT NULL,
            chunk_index INTEGER NOT NULL,
            content TEXT NOT NULL
        );

        CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts
        USING fts5(
            file_path,
            content,
            tokenize = 'unicode61'
        );

        CREATE INDEX IF NOT EXISTS idx_chunks_file_path
        ON chunks(file_path);
        """;

        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection($"Data Source={_dbPath}");
        connection.Open();
        return connection;
    }

    public async Task<int> RebuildAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        var files = EnumerateIndexableFiles(projectPath).ToList();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        try
        {
            using (var clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = """
                DELETE FROM chunks;
                DELETE FROM chunks_fts;
                DELETE FROM files;
                """;
                clear.ExecuteNonQuery();
            }

            var indexedFiles = 0;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string content;

                try
                {
                    content = await File.ReadAllTextAsync(file, cancellationToken);
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(content))
                    continue;

                var relativePath = Path.GetRelativePath(projectPath, file);
                var info = new FileInfo(file);

                InsertFile(connection, transaction, relativePath, info);

                var chunks = SplitIntoChunks(content);

                for (var i = 0; i < chunks.Count; i++)
                {
                    InsertChunk(
                        connection,
                        transaction,
                        relativePath,
                        i,
                        chunks[i]);
                }

                indexedFiles++;
            }

            transaction.Commit();
            return indexedFiles;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static void InsertFile(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string relativePath,
        FileInfo info)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;

        command.CommandText = """
        INSERT INTO files (path, modified_utc, size_bytes)
        VALUES ($path, $modified, $size);
        """;

        command.Parameters.AddWithValue("$path", relativePath);
        command.Parameters.AddWithValue("$modified", info.LastWriteTimeUtc.ToString("O"));
        command.Parameters.AddWithValue("$size", info.Length);

        command.ExecuteNonQuery();
    }

    private static void InsertChunk(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string relativePath,
        int chunkIndex,
        string content)
    {
        using (var chunkCommand = connection.CreateCommand())
        {
            chunkCommand.Transaction = transaction;

            chunkCommand.CommandText = """
            INSERT INTO chunks (file_path, chunk_index, content)
            VALUES ($path, $index, $content);
            """;

            chunkCommand.Parameters.AddWithValue("$path", relativePath);
            chunkCommand.Parameters.AddWithValue("$index", chunkIndex);
            chunkCommand.Parameters.AddWithValue("$content", content);

            chunkCommand.ExecuteNonQuery();
        }

        using (var ftsCommand = connection.CreateCommand())
        {
            ftsCommand.Transaction = transaction;

            ftsCommand.CommandText = """
            INSERT INTO chunks_fts (file_path, content)
            VALUES ($path, $content);
            """;

            ftsCommand.Parameters.AddWithValue("$path", relativePath);
            ftsCommand.Parameters.AddWithValue("$content", content);

            ftsCommand.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<SearchResult> Search(
        string query,
        int limit = 8)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<SearchResult>();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        command.CommandText = """
        SELECT
            file_path,
            snippet(chunks_fts, 1, '', '', ' … ', 48) AS snippet_text,
            bm25(chunks_fts) AS score
        FROM chunks_fts
        WHERE chunks_fts MATCH $query
        ORDER BY score
        LIMIT $limit;
        """;

        command.Parameters.AddWithValue("$query", BuildSafeFtsQuery(query));
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<SearchResult>();

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            results.Add(new SearchResult(
                reader.GetString(0),
                reader.IsDBNull(1) ? "" : reader.GetString(1),
                reader.IsDBNull(2) ? 0 : reader.GetDouble(2)));
        }

        return results;
    }

    private static string BuildSafeFtsQuery(string query)
    {
        var terms = query
            .Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries)
            .Where(x => x.Length >= 2)
            .Take(12)
            .Select(x => $"\"{x.Replace("\"", "\"\"")}\"");

        return string.Join(" OR ", terms);
    }

    private static List<string> SplitIntoChunks(string content)
    {
        const int targetChars = 3500;
        const int overlapChars = 500;

        var chunks = new List<string>();
        var start = 0;

        while (start < content.Length)
        {
            var length = Math.Min(targetChars, content.Length - start);
            var chunk = content.Substring(start, length);

            chunks.Add(chunk);

            if (start + length >= content.Length)
                break;

            start += Math.Max(1, length - overlapChars);
        }

        return chunks;
    }

    private static IEnumerable<string> EnumerateIndexableFiles(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();

            IEnumerable<string> directories;

            try
            {
                directories = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var dir in directories)
            {
                var name = Path.GetFileName(dir);

                if (IgnoredFolders.Contains(name))
                    continue;

                if (name.StartsWith(
                    "build_",
                    StringComparison.OrdinalIgnoreCase))
                    continue;

                stack.Push(dir);
            }

            IEnumerable<string> files;

            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                var extension = Path.GetExtension(file);

                if (!IndexableExtensions.Contains(extension))
                    continue;

                FileInfo info;

                try
                {
                    info = new FileInfo(file);
                }
                catch
                {
                    continue;
                }

                if (info.Length > 5 * 1024 * 1024)
                    continue;

                yield return file;
            }
        }
    }
}

public sealed record SearchResult(
    string FilePath,
    string Snippet,
    double Score);


