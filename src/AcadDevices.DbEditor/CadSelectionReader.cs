using System;
using System.Collections.Generic;
using AcadDevices.Core;

namespace AcadDevices.DbEditor
{
    internal sealed class CadSelectionReadResult
    {
        internal List<CadObjectSnapshot> Objects { get; } = new List<CadObjectSnapshot>();
        internal List<string> Errors { get; } = new List<string>();
    }

    internal static class CadSelectionReader
    {
        internal static CadSelectionReadResult Read<T>(IReadOnlyList<T> selected, Func<T, CadObjectSnapshot> read,
            Action advance = null)
        {
            var result = new CadSelectionReadResult();
            for (var index = 0; index < selected.Count; index++)
            {
                try
                {
                    result.Objects.Add(read(selected[index]));
                }
                catch (InvalidOperationException error)
                {
                    result.Errors.Add($"Объект {index + 1}: {error.Message}");
                }
                advance?.Invoke();
            }
            return result;
        }
    }
}
