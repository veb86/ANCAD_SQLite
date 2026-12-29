using System;
#if NANOCAD
using Teigha.DatabaseServices;
using HostMgd.EditorInput;
using Teigha.Runtime;
using AcException = Teigha.Runtime.Exception;
#else
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcException = Autodesk.AutoCAD.Runtime.Exception;
#endif

namespace AcadDevices.DbEditor
{
    // PICKFIRST and one read-only transaction follow the approach in acadPaletteSetXDATA/AutoCadSelectionSource.
    internal static class AutoCadSelectionSource
    {
        internal static ObjectId[] GetSelectedIds(Editor editor)
        {
            var selection = editor.SelectImplied();
            return selection.Status == PromptStatus.OK ? selection.Value.GetObjectIds() : Array.Empty<ObjectId>();
        }

        internal static CadSelectionReadResult Read(Database drawing, ObjectId[] ids)
        {
            using (var transaction = drawing.TransactionManager.StartOpenCloseTransaction())
            using (var progress = new ProgressMeter())
            {
                var reader = new AutoCadObjectReader(transaction);
                progress.Start("Чтение выделенных объектов");
                try
                {
                    progress.SetLimit(ids.Length);
                    return CadSelectionReader.Read(ids, id =>
                    {
                        string handle = null;
                        try
                        {
                            if (id.IsNull || !id.IsValid)
                                throw new InvalidOperationException("Объект отсутствует.");
                            handle = id.Handle.ToString();
                            if (id.IsErased)
                                throw new InvalidOperationException("Объект удалён.");
                            if (!(transaction.GetObject(id, OpenMode.ForRead) is Entity entity))
                                throw new InvalidOperationException("Не удалось открыть примитив.");
                            return reader.Read(entity);
                        }
                        catch (System.Exception error) when (error is AcException || error is InvalidOperationException)
                        {
                            throw new InvalidOperationException(handle == null ? error.Message : $"[{handle}] {error.Message}", error);
                        }
                    }, progress.MeterProgress);
                }
                finally
                {
                    progress.Stop();
                }
            }
        }
    }
}
