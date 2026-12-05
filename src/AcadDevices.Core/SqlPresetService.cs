using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using static AcadDevices.Core.SqliteDatabase;

namespace AcadDevices.Core
{
    public sealed class SqlPresetReport
    {
        internal SqlPresetReport(int created, int updated, int? errorLine = null, string error = null)
        {
            Created = created;
            Updated = updated;
            ErrorLine = errorLine;
            Error = error;
        }

        public int Created { get; }
        public int Updated { get; }
        public int? ErrorLine { get; }
        public string Error { get; }
        public bool Success => Error == null;
    }

    /// <summary>Applies packages of persistent SQLite views to the main database.</summary>
    public sealed class SqlPresetService
    {
        private readonly SqliteDatabase database;

        public SqlPresetService(SqliteDatabase database)
        {
            this.database = database ?? throw new ArgumentNullException(nameof(database));
        }

        public SqlPresetReport ApplyFile(string path) => ApplySqlScript(File.ReadAllText(path));

        public SqlPresetReport ApplySqlScript(string sqlText)
        {
            if (sqlText == null)
                throw new ArgumentNullException(nameof(sqlText));
            var line = 1;
            try
            {
                var statements = ReadStatements(sqlText).ToArray();
                var remainingCreates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var statement in statements.Reverse())
                {
                    if (statement.Create)
                        remainingCreates.Add(statement.Name);
                    else if (!remainingCreates.Contains(statement.Name))
                        throw new PresetException(statement.Line, "После DROP VIEW требуется CREATE VIEW для того же имени в пресете.");
                }

                using (var connection = database.OpenConnection())
                using (var transaction = connection.BeginTransaction())
                {
                    var existing = new HashSet<string>(GetObjectNames(connection, true, transaction),
                        StringComparer.OrdinalIgnoreCase);
                    var installed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var statement in statements)
                    {
                        line = statement.Line;
                        using (var drop = new SQLiteCommand($"DROP VIEW IF EXISTS main.{Quote(statement.Name)}", connection, transaction))
                            drop.ExecuteNonQuery();
                        if (!statement.Create)
                        {
                            installed.Remove(statement.Name);
                            continue;
                        }

                        using (var command = new SQLiteCommand(statement.Sql, connection, transaction))
                            command.ExecuteNonQuery();
                        installed[statement.Name] = line;
                    }

                    foreach (var view in installed)
                    {
                        line = view.Value;
                        ModelDatabaseBuilder.ReadView(transaction, view.Key);
                    }

                    var updated = installed.Keys.Count(existing.Contains);
                    transaction.Commit();
                    return new SqlPresetReport(installed.Count - updated, updated);
                }
            }
            catch (PresetException error)
            {
                return new SqlPresetReport(0, 0, error.Line, error.Message);
            }
            catch (SQLiteException error)
            {
                return new SqlPresetReport(0, 0, line, error.Message);
            }
        }

        private sealed class PresetException : Exception
        {
            internal PresetException(int line, string message) : base(message) { Line = line; }
            internal int Line { get; }
        }

        private sealed class Statement
        {
            internal int Line { get; set; }
            internal bool Create { get; set; }
            internal string Name { get; set; }
            internal string Sql { get; set; }
        }

        private sealed class Token
        {
            internal int Offset { get; set; }
            internal int Line { get; set; }
            internal char Delimiter { get; set; }
            internal string Text { get; set; }

            internal bool Is(string text) => Delimiter == '\0' &&
                string.Equals(Text, text, StringComparison.OrdinalIgnoreCase);
        }

        private static IEnumerable<Statement> ReadStatements(string sql)
        {
            var zero = sql.IndexOf('\0');
            if (zero >= 0)
            {
                var line = 1;
                for (var index = 0; index < zero; index++)
                    CountNewline(sql, index, ref line);
                throw new PresetException(line, "Пресет содержит недопустимый нулевой символ.");
            }
            var tokens = new List<Token>();
            foreach (var token in Tokenize(sql))
            {
                if (!token.Is(";"))
                {
                    tokens.Add(token);
                    continue;
                }
                if (tokens.Count == 0)
                    continue;
                yield return ParseStatement(tokens, sql, token.Offset + 1);
                tokens.Clear();
            }
            if (tokens.Count > 0)
                yield return ParseStatement(tokens, sql, sql.Length);
        }

        private static Statement ParseStatement(List<Token> tokens, string sql, int end)
        {
            var line = tokens[0].Line;
            var create = tokens[0].Is("CREATE");
            if (!(create || tokens[0].Is("DROP")) || tokens.Count < 3 || !tokens[1].Is("VIEW"))
                throw new PresetException(line, "В пресете разрешены команды CREATE VIEW и DROP VIEW для основной базы.");

            var index = 2;
            if (tokens[index].Is("IF"))
            {
                if (create && tokens.Count > 5 && tokens[3].Is("NOT") && tokens[4].Is("EXISTS"))
                    index = 5;
                else if (!create && tokens.Count > 4 && tokens[3].Is("EXISTS"))
                    index = 4;
                else
                    throw new PresetException(line, "Неверная конструкция IF в определении представления.");
            }
            var name = tokens[index++];
            if (index < tokens.Count && tokens[index].Is("."))
            {
                if (!string.Equals(name.Text, "main", StringComparison.OrdinalIgnoreCase) || ++index >= tokens.Count)
                    throw new PresetException(line, "Пресет должен ссылаться на представления основной базы (main).");
                name = tokens[index++];
            }
            if (name.Text.Length == 0 || !create && index != tokens.Count)
                throw new PresetException(line, "Неверное имя представления или лишние слова после DROP VIEW.");

            return new Statement
            {
                Line = line,
                Create = create,
                Name = name.Text,
                Sql = sql.Substring(tokens[0].Offset, end - tokens[0].Offset)
            };
        }

        private static IEnumerable<Token> Tokenize(string sql)
        {
            var line = 1;
            for (var index = 0; index < sql.Length;)
            {
                var start = index;
                var startLine = line;
                var character = sql[index++];
                if (char.IsWhiteSpace(character) || character == '\uFEFF')
                {
                    CountNewline(sql, start, ref line);
                    continue;
                }
                if (character == '-' && index < sql.Length && sql[index] == '-')
                {
                    while (index < sql.Length && sql[index] != '\n')
                        CountNewline(sql, index++, ref line);
                    continue;
                }
                if (character == '/' && index < sql.Length && sql[index] == '*')
                {
                    var close = sql.IndexOf("*/", index + 1, StringComparison.Ordinal);
                    if (close < 0)
                        throw new PresetException(line, "Незакрытый SQL-комментарий.");
                    while (index < close)
                        CountNewline(sql, index++, ref line);
                    index = close + 2;
                    continue;
                }
                if (character == '\'' || character == '"' || character == '`' || character == '[')
                {
                    var close = character == '[' ? ']' : character;
                    var closed = false;
                    while (index < sql.Length)
                    {
                        var current = sql[index++];
                        CountNewline(sql, index - 1, ref line);
                        if (current != close)
                            continue;
                        if (close != ']' && index < sql.Length && sql[index] == close)
                        {
                            index++;
                            continue;
                        }
                        closed = true;
                        break;
                    }
                    if (!closed)
                        throw new PresetException(startLine, "Незакрытая кавычка в SQL-пресете.");
                    var content = sql.Substring(start + 1, index - start - 2);
                    if (close != ']')
                        content = content.Replace(new string(close, 2), close.ToString());
                    yield return new Token { Offset = start, Line = startLine, Delimiter = character, Text = content };
                    continue;
                }
                if (IsIdentifier(character))
                    while (index < sql.Length && IsIdentifier(sql[index]))
                        index++;
                yield return new Token { Offset = start, Line = startLine, Text = sql.Substring(start, index - start) };
            }
        }

        private static bool IsIdentifier(char character) =>
            char.IsLetterOrDigit(character) || character == '_' || character == '$' || character >= '\u0080';

        private static void CountNewline(string sql, int index, ref int line)
        {
            if (sql[index] == '\n' || sql[index] == '\r' && (index + 1 == sql.Length || sql[index + 1] != '\n'))
                line++;
        }
    }
}
