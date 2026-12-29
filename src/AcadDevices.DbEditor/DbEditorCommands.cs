using System;
using System.Globalization;
#if NANOCAD
using HostMgd.ApplicationServices;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using Teigha.Runtime;
using AcadApplication = HostMgd.ApplicationServices.Application;
#else
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadApplication = Autodesk.AutoCAD.ApplicationServices.Application;
#endif

namespace AcadDevices.DbEditor
{
    public sealed class DbEditorCommands
    {
        [CommandMethod("DB_EDIT")]
        public void EditDatabase()
        {
            var document = AcadApplication.DocumentManager.MdiActiveDocument;
            using (var editor = new DbEditorForm(allowDrawingSelection: document != null))
            {
                AcadApplication.ShowModalDialog(editor);
                if (editor.RequestedHandle == null || document == null)
                    return;
                try
                {
                    ZoomToHandle(document, editor.RequestedHandle);
                }
                catch (System.Exception error)
                {
                    document.Editor.WriteMessage($"\nНе удалось показать объект {editor.RequestedHandle}: {error.Message}");
                }
            }
        }

        private static void ZoomToHandle(Document document, string handle)
        {
            if (!long.TryParse(handle, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                throw new FormatException("Ожидается шестнадцатеричный Handle.");
            var id = document.Database.GetObjectId(false, new Handle(value), 0);
            using (var transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.OwnerId != document.Database.CurrentSpaceId)
                    throw new InvalidOperationException("Объект не найден в текущем пространстве чертежа.");
                var bounds = entity.GeometricExtents;
                using (var view = document.Editor.GetCurrentView())
                {
                    var projection = Matrix3d.PlaneToWorld(view.ViewDirection);
                    projection = Matrix3d.Displacement(view.Target - Point3d.Origin) * projection;
                    projection = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) * projection;
                    bounds.TransformBy(projection.Inverse());
                    var aspect = view.Width / view.Height;
                    var width = Math.Max(bounds.MaxPoint.X - bounds.MinPoint.X, view.Width * 0.01);
                    var height = Math.Max(bounds.MaxPoint.Y - bounds.MinPoint.Y, view.Height * 0.01);
                    view.CenterPoint = new Point2d((bounds.MinPoint.X + bounds.MaxPoint.X) / 2,
                        (bounds.MinPoint.Y + bounds.MaxPoint.Y) / 2);
                    view.Height = Math.Max(height, width / aspect) * 1.15;
                    view.Width = view.Height * aspect;
                    document.Editor.SetCurrentView(view);
                }
                transaction.Commit();
            }
            document.Editor.SetImpliedSelection(new[] { id });
        }
    }
}
