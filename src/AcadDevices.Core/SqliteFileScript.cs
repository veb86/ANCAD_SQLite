using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;

namespace AcadDevices.Core
{
    public sealed class SqliteScriptException : Exception
    {
        internal SqliteScriptException(int line, string message, string statement = null, Exception cause = null)
            : base(message, cause)
        {
            Line = line;
            Statement = statement;
        }

        public int Line { get; }
        public string Statement { get; }
    }

    internal static class SqliteFileScript
    {
        internal static CadExportResult Run(SQLiteConnection connection, string sql, string destination)
        {
            DataTable rows = null;
            var count = 0;
            Statement transactionStart = null;
            var allowVacuum = false;
            SQLiteAuthorizerEventHandler authorize = (sender, args) =>
            {
                if (args.ActionCode == SQLiteAuthorizerActionCode.Attach &&
                    !(allowVacuum && string.IsNullOrEmpty(args.Argument1)) ||
                    args.ActionCode == SQLiteAuthorizerActionCode.Function && Same(args.Argument2, "load_extension") ||
                    args.ActionCode == SQLiteAuthorizerActionCode.Pragma && args.Argument2 != null &&
                    (Same(args.Argument1, "temp_store_directory") || Same(args.Argument1, "data_store_directory")))
                    args.ReturnCode = SQLiteAuthorizerReturnCode.Deny;
            };

            connection.Authorize += authorize;
            try
            {
                foreach (var statement in Statements(sql))
                {
                    allowVacuum = statement.PlainVacuum;
                    try
                    {
                        using (var command = new SQLiteCommand(statement.Sql, connection))
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.FieldCount != 0)
                                rows = SqliteDatabase.ReadSqlResult(reader);
                        }
                    }
                    catch (SQLiteException error)
                    {
                        throw new SqliteScriptException(statement.Line, error.Message, statement.Sql, error);
                    }
                    count++;
                    if (connection.AutoCommit)
                        transactionStart = null;
                    else if (transactionStart == null)
                        transactionStart = statement;
                }

                if (count == 0)
                    throw new SqliteScriptException(1, "SQL-сценарий не содержит команд.");
                if (transactionStart != null)
                    throw new SqliteScriptException(transactionStart.Line,
                        "SQL-сценарий завершился с открытой транзакцией. Добавьте COMMIT или ROLLBACK.",
                        transactionStart.Sql);
                return new CadExportResult(destination, count, rows);
            }
            finally
            {
                // A failed script can have committed earlier statements in the working file.
                // Disposing the connection rolls back any open transaction; the caller discards the file.
                connection.Authorize -= authorize;
            }
        }

        private sealed class Statement
        {
            internal Statement(string sql, int line, bool plainVacuum)
            {
                Sql = sql;
                Line = line;
                PlainVacuum = plainVacuum;
            }

            internal string Sql { get; }
            internal int Line { get; }
            internal bool PlainVacuum { get; }
        }

        private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<Statement> Statements(string sql)
        {
            var zero = sql.IndexOf('\0');
            if (zero >= 0)
            {
                var line = 1;
                for (var index = 0; index < zero; index++)
                    CountNewline(sql, index, ref line);
                throw new SqliteScriptException(line, "SQL-сценарий содержит недопустимый нулевой символ.");
            }

            var start = 0;
            var startLine = 1;
            var words = 0;
            var explainPrefix = false;
            var createPrefix = false;
            var trigger = false;
            var triggerStepEnded = false;
            var triggerEnd = false;
            var vacuum = false;
            var vacuumInto = false;
            foreach (var token in Tokens(sql))
            {
                if (token.Is(sql, ";"))
                {
                    if (words == 0)
                        continue;
                    if (trigger && !triggerEnd)
                    {
                        triggerStepEnded = true;
                        continue;
                    }
                    yield return new Statement(sql.Substring(start, token.Offset + 1 - start), startLine, vacuum && !vacuumInto);
                    words = 0;
                    explainPrefix = createPrefix = trigger = triggerStepEnded = triggerEnd = vacuumInto = false;
                    continue;
                }

                if (words == 0)
                {
                    start = token.Offset;
                    startLine = token.Line;
                    explainPrefix = token.Is(sql, "EXPLAIN");
                    createPrefix = token.Is(sql, "CREATE");
                    vacuum = token.Is(sql, "VACUUM");
                }
                else if (explainPrefix)
                {
                    createPrefix = token.Is(sql, "CREATE");
                    explainPrefix = words == 1 && token.Is(sql, "QUERY") || words == 2 && token.Is(sql, "PLAN");
                }
                else if (createPrefix)
                {
                    trigger = token.Is(sql, "TRIGGER");
                    createPrefix = token.Is(sql, "TEMP") || token.Is(sql, "TEMPORARY");
                }
                if (token.Is(sql, "INTO"))
                    vacuumInto = true;
                triggerEnd = triggerStepEnded && token.Is(sql, "END");
                triggerStepEnded = false;
                words++;
            }
            if (words != 0)
                yield return new Statement(sql.Substring(start), startLine, vacuum && !vacuumInto);
        }

        private struct Token
        {
            internal int Offset;
            internal int Length;
            internal int Line;

            internal bool Is(string sql, string text) => Length == text.Length &&
                string.Compare(sql, Offset, text, 0, Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static IEnumerable<Token> Tokens(string sql)
        {
            var line = 1;
            for (var index = 0; index < sql.Length;)
            {
                var start = index;
                var startLine = line;
                var character = sql[index++];
                if (character == ' ' || character >= '\t' && character <= '\r' || character == '\uFEFF')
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
                    var end = close < 0 ? sql.Length : close + 2;
                    while (index < end)
                        CountNewline(sql, index++, ref line);
                    continue;
                }
                if (character == '\'' || character == '"' || character == '`' || character == '[')
                {
                    var close = character == '[' ? ']' : character;
                    while (index < sql.Length)
                    {
                        var current = sql[index++];
                        CountNewline(sql, index - 1, ref line);
                        if (current != close)
                            continue;
                        if (close == ']' || index == sql.Length || sql[index] != close)
                            break;
                        index++;
                    }
                }
                else if (IdentifierCharacter(character))
                {
                    while (index < sql.Length && IdentifierCharacter(sql[index]))
                        index++;
                }
                yield return new Token { Offset = start, Length = index - start, Line = startLine };
            }
        }

        private static bool IdentifierCharacter(char character) =>
            char.IsLetterOrDigit(character) || character == '_' || character == '$' || character >= '\u0080';

        private static void CountNewline(string sql, int index, ref int line)
        {
            if (sql[index] == '\n' || sql[index] == '\r' && (index + 1 == sql.Length || sql[index + 1] != '\n'))
                line++;
        }
    }
}
