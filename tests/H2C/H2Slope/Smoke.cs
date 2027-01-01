using System;
using System.Linq;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using H2Slope;

public sealed class Smoke
{
    private static Handle linkedHandle;

    [CommandMethod("H2SMOKE")]
    public void Test()
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        var db = doc.Database;
        try
        {
            CheckSettingsMemory();
            ObjectId idA, idB, annot;
            var settings = new Settings { ModelM = 0.001, ShowDistance = true };
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var model = (BlockTableRecord)tr.GetObject(Drawing.ModelSpace(db), OpenMode.ForWrite);
                idA = AddPoint(model, tr, 0);
                idB = AddPoint(model, tr, 10000);
                var relation = new Relation { A = new End { Id = idA }, B = new End { Id = idB }, DrawingId = settings.DrawingId, PlotFactor = 200 };
                var a = new Sample { Point = Point3d.Origin, First = 52.100 };
                var b = new Sample { Point = new Point3d(10000, 0, 918), First = 51.950 };
                var down = Result.Calculate(a, b, relation, settings);
                Require(down.Shape == 0 && down.Label(2) == "1.50%" && down.Length == 10, "WCS XY and downslope");
                b.First = 52.250;
                Require(Result.Calculate(a, b, relation, settings).Shape == 1, "reverse arrow");
                b.First = 52.100;
                Require(Result.Calculate(a, b, relation, settings).Shape == 2, "flat");
                b.First = 52.10001;
                Require(Result.Calculate(a, b, relation, settings).Label(2) == "<0.01%", "nonzero threshold");
                b.First = 0;
                relation.B.Relative = true;
                try
                {
                    Result.Calculate(a, b, relation, settings);
                    throw new System.Exception("Expected missing datum fault");
                }
                catch (SlopeFault) { }
                settings.RelativeZero = 51.950;
                Require(Result.Calculate(a, b, relation, settings).Label(2) == "1.50%", "mixed datum");
                relation.B.Relative = false;
                Drawing.SaveSettings(db, tr, settings);
                Drawing.EnsureShapes(db, tr, settings);
                var block = Drawing.Create(db, tr, relation, settings);
                annot = block.ObjectId;
                Drawing.Render(db, tr, block, relation, settings, down);
                tr.Commit();
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(annot, OpenMode.ForRead);
                var relation = Drawing.ReadRelation(block, tr);
                var recovered = Drawing.ReadSettings(db, tr);
                Require(Drawing.Owns(block, relation, recovered), "drawing ownership");
                Require(relation.A.Id == idA && relation.B.Id == idB, "persistent pointers");
                var att = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().First(), OpenMode.ForRead);
                Require(att.TextString == "1.50%", "upper slope text");
                var lower = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().Last(), OpenMode.ForRead);
                Require(lower.Tag == "LENGTH" && lower.TextString == "10.00 m" && !lower.Invisible, "lower length text");
                Require(lower.GeometricExtents.MaxPoint.Y < block.Position.Y, "length below arrow");
                relation.SlopeOverride = "7.25";
                relation.LengthOverride = "12.3";
                Drawing.Render(db, tr, block, relation, recovered, Result.Calculate(
                    new Sample { Point = Point3d.Origin, First = 52.1 },
                    new Sample { Point = new Point3d(10000, 0, 0), First = 51.95 }, relation, recovered));
                Require(att.TextString == "7.25%" && lower.TextString == "12.3 m", "manual labels");
                recovered.ShowLengthUnit = false;
                Require(relation.LengthText(new Result { Length = 10 }, recovered) == "12.3", "unitless manual distance");
                relation.LengthOverride = "";
                Require(relation.LengthText(new Result { Length = 10 }, recovered) == "10.00", "unitless calculated distance");
                relation.ShowLengthUnit = true;
                Require(relation.LengthText(new Result { Length = 10 }, recovered) == "10.00 m", "local unit override");
                relation.LengthOverride = "12.3";
                relation.ShowSlope = false;
                relation.ShowDistance = 0;
                var hidden = Result.Calculate(new Sample { Point = Point3d.Origin, First = 52.1 },
                    new Sample { Point = new Point3d(10000, 0, 0), First = 51.95 }, relation, recovered);
                Drawing.Render(db, tr, block, relation, recovered, hidden);
                Require(att.Invisible && lower.Invisible, "independent display switches off");
                relation.ShowSlope = true;
                relation.ShowDistance = 1;
                relation.SlopeOverride = "";
                relation.LengthOverride = "";
                Drawing.Render(db, tr, block, relation, recovered, hidden);
                Require(!att.Invisible && !lower.Invisible && att.TextString == "1.50%" && lower.TextString == "10.00 m", "blank restores auto");
                relation.SlopeOverride = "7.25";
                relation.LengthOverride = "12.3";
                relation.Style = new Settings().WithStyle(recovered);
                Drawing.SaveRelation(block, tr, relation);
                relation.Style = null;
                relation.SlopeOverride = "";
                relation.LengthOverride = "";
                Require(relation.PlotFactor == 200 && att.Height == 500 && att.ColorIndex == 7,
                    "stored scale and white text");
                var shape = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
                var parts = shape.Cast<ObjectId>().Select(id => (Entity)tr.GetObject(id, OpenMode.ForRead)).ToArray();
                Require(parts.Length == 2 && parts[0] is Line && parts[1] is Solid &&
                    parts.All(part => part.ColorIndex == 3), "filled green half arrow");
                Require(Math.Abs(att.WidthFactor - 0.75) < 1e-10, "default width");
                var points = att.GeometricExtents;
                double gap = points.MinPoint.Y - block.Position.Y;
                Require(Math.Abs(gap / att.Height - 0.2) < 0.02, "default gap " + gap);
                Require(block.Layer == "DIM_SYMB", "default symbol layer");
                recovered.Layer = "H2_TEST_DIM";
                recovered.Gap = 0.35;
                recovered.ArrowStyle = 2;
                recovered.ArrowMm = 4;
                recovered.WidthFactor = 0.58;
                Drawing.SaveSettings(db, tr, recovered);
                Require(Math.Abs(Drawing.ReadSettings(db, tr).WidthFactor - 0.58) < 1e-10, "stored width");
                Require(new Settings { ModelM = 1 }.HeightFor(0.5) == 1.25, "meter drawing scale");
                var reverse = Result.Calculate(new Sample { Point = Point3d.Origin, First = 52.1 },
                    new Sample { Point = new Point3d(10000, 0, 0), First = 52.25 }, relation, recovered);
                Require(Drawing.Render(db, tr, block, relation, recovered, reverse, true), "derived reverse update");
                Require(!Drawing.Render(db, tr, block, relation, recovered, reverse, true), "idempotence");
                Require(Math.Abs(att.WidthFactor - 0.58) < 1e-10, "updated width");
                Require(block.Layer == "H2_TEST_DIM", "changed layer");
                Require(Math.Abs((att.GeometricExtents.MinPoint.Y - block.Position.Y) / att.Height - 0.35) < 0.02, "changed gap");
                var newDef = (BlockTableRecord)tr.GetObject(block.BlockTableRecord, OpenMode.ForRead);
                var circle = newDef.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead)).OfType<Circle>().Single();
                Require(Math.Abs(circle.Radius * block.ScaleFactors.X - 4 * 200 * 0.22) < 1e-8, "sized point arrow");
                for (int style = 0; style < 6; style++)
                {
                    var partsForStyle = SlopeGraphic.Arrow(Point3d.Origin, Vector3d.XAxis, 1, 0, style, 1.2).ToArray();
                    Require(partsForStyle.Length == (style == 5 ? 1 : 2), "arrow option " + style);
                    foreach (var part in partsForStyle)
                        part.Dispose();
                }
                var flipped = Result.Calculate(new Sample { Point = new Point3d(10000, 0, 0), First = 52.1 },
                    new Sample { Point = Point3d.Origin, First = 51.95 }, relation, recovered);
                Drawing.Render(db, tr, block, relation, recovered, flipped, true);
                Require(Math.Abs(att.Rotation) < 1e-10, "reversed endpoints read left to right");
                Require(att.GeometricExtents.MinPoint.Y > block.Position.Y, "reversed label above arrow");
                tr.Commit();
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(annot, OpenMode.ForRead);
                var relation = Drawing.ReadRelation(block, tr);
                var att = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().First(), OpenMode.ForRead);
                var length = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().Last(), OpenMode.ForRead);
                var definition = block.BlockTableRecord;
                var blockPosition = block.Position;
                var labelPosition = att.Position;
                var table = (LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForWrite);
                table.IsLocked = true;
                try
                {
                    Drawing.Render(db, tr, block, relation, settings, null, true);
                    throw new System.Exception("Expected locked layer fault");
                }
                catch (SlopeFault) { }
                table.IsLocked = false;
                Require(Drawing.Render(db, tr, block, relation, settings, null, true), "unavailable graphics changed");
                Require(!Drawing.Render(db, tr, block, relation, settings, null, true), "unavailable rendering idempotent");
                Require(att.TextString == "1.50%" && att.ColorIndex == 1 &&
                    length.TextString == "10.00 m" && length.ColorIndex == 1, "last values in red");
                Require(block.BlockTableRecord == definition && block.Position == blockPosition &&
                    att.Position == labelPosition, "retain geometry");
                var refreshed = Result.Calculate(new Sample { Point = Point3d.Origin, First = 52.1 },
                    new Sample { Point = new Point3d(10000, 0, 0), First = 52.3 }, relation, settings);
                Drawing.Render(db, tr, block, relation, settings, refreshed, true);
                Require(att.TextString == "7.25%" && length.TextString == "12.3 m" &&
                    att.ColorIndex == 7 && length.ColorIndex == 7, "recovery restores current overrides and normal color");
                Drawing.Render(db, tr, block, relation, settings, null, true);
                tr.Commit();
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var block = Drawing.Create(db, tr, new Relation
                {
                    A = new End { Id = idA }, B = new End { Id = idB }, DrawingId = settings.DrawingId
                }, settings);
                var relation = Drawing.ReadRelation(block, tr);
                var result = Result.Calculate(new Sample { Point = Point3d.Origin, First = 52.1 },
                    new Sample { Point = new Point3d(10000, 0, 0), First = 51.95 }, relation, settings);
                Drawing.Render(db, tr, block, relation, settings, result);
                var dictionary = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForWrite);
                var extra = new Xrecord();
                dictionary.SetAt("H2_TEST_OTHER_DATA", extra);
                tr.AddNewlyCreatedDBObject(extra, true);
                var definition = block.BlockTableRecord;
                var position = block.Position;
                var labels = block.AttributeCollection.Cast<ObjectId>().ToArray();
                Drawing.Render(db, tr, block, relation, settings, null, true);
                Require(labels.All(id => ((AttributeReference)tr.GetObject(id, OpenMode.ForRead)).ColorIndex == 1), "lost labels red");
                Require(Drawing.Detach(block, tr), "detach associated block");
                Require(labels.All(id => ((AttributeReference)tr.GetObject(id, OpenMode.ForRead)).ColorIndex == 7), "detached labels white");
                Require(Drawing.ReadRelation(block, tr) == null && dictionary.Contains("H2_TEST_OTHER_DATA"),
                    "remove only relation");
                Require(!Drawing.Detach(block, tr), "detach already ordinary block");
                Require(block.BlockTableRecord == definition && block.Position == position &&
                    labels.SequenceEqual(block.AttributeCollection.Cast<ObjectId>()), "detached block graphics unchanged");
                tr.Commit();
            }
            // Temporary changes only. Keep the original DWG fixture for reopen/undo checks.
            using (var tr = db.TransactionManager.StartTransaction())
            {
                int reads = 0;
                Sample Elevation(Entity source)
                {
                    reads++;
                    return new Sample { Point = ((DBPoint)source).Position, First = source.ObjectId == idA ? 52.1 : 51.95 };
                }
                var audit = new SlopeAudit(db, tr, false, Elevation);
                var first = audit.Scan(tr).Single();
                Require(first.Id == annot && first.Computed == "1.50%" && first.Displayed == "7.25%" &&
                    first.Update && !first.Bind, "stale slope and detached block omitted");
                var original = (BlockReference)tr.GetObject(annot, OpenMode.ForRead);
                var upper = (AttributeReference)tr.GetObject(original.AttributeCollection.Cast<ObjectId>().First(), OpenMode.ForRead);
                Require(upper.ColorIndex == 1, "scan must not render");
                Require(audit.Update(tr, annot) && upper.ColorIndex == 7 && upper.TextString == "7.25%", "manual text preserved");
                Require(!audit.Scan(tr).Single().Update, "idempotent after update");
                var linked = Drawing.Create(db, tr, new Relation { DrawingId = settings.DrawingId,
                    A = new End { Id = idA }, B = new End { Id = idB } }, settings);
                Require(audit.Update(tr, linked.ObjectId), "rebuild missing graphics");
                var label = (AttributeReference)tr.GetObject(linked.AttributeCollection.Cast<ObjectId>().First(), OpenMode.ForWrite);
                label.TextString = "9%";
                var mismatch = audit.Scan(tr).Single(row => row.Id == linked.ObjectId);
                Require(mismatch.Update && mismatch.Displayed == "9%" && label.TextString == "9%", "changed slope recognized");
                Require(audit.Update(tr, linked.ObjectId) && label.TextString == "1.50%" &&
                    audit.Scan(tr).Single(row => row.Id == linked.ObjectId).Issue == null && reads == 2,
                    "selective update and shared endpoints");
                var layer = (LayerTableRecord)tr.GetObject(linked.LayerId, OpenMode.ForWrite);
                label.TextString = "8%";
                layer.IsLocked = true;
                Require(!audit.Scan(tr).Single(row => row.Id == linked.ObjectId).Update, "locked label protected");
                layer.IsLocked = false;
                var unavailable = new SlopeAudit(db,tr,false,source => {throw new SlopeFault("missing reader",true);}).Scan(tr);
                Require(unavailable.Length == 2 && unavailable.All(row=>row.Issue=="天正不可用" && !row.Update && !row.Bind),
                    "no rebinding when reader unavailable, including cached failure");
                tr.GetObject(idA, OpenMode.ForWrite).Erase();
                var broken = new SlopeAudit(db, tr, false, Elevation).Scan(tr);
                Require(broken.Length == 2 && broken.All(row => !row.Update && row.Bind), "deleted endpoint needs binding");
                Require(new SlopeAudit(db,tr,true,Elevation).Scan(tr).All(row=>!row.Bind && !row.Update),"read only");
            }
            doc.Editor.WriteMessage("\nH2_AUDIT_OK");
            doc.Editor.WriteMessage("\nH2_SMOKE_OK");
        }
        catch (System.Exception ex)
        {
            doc.Editor.WriteMessage("\nH2_SMOKE_FAIL " + ex);
        }
    }

    [CommandMethod("H2SMOKEREOPEN")]
    public void TestReopen()
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        var db = doc.Database;
        try
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tr);
                var space = (BlockTableRecord)tr.GetObject(Drawing.ModelSpace(db), OpenMode.ForRead);
                int found = 0, detached = 0;
                foreach (ObjectId id in space)
                {
                    if (id.ObjectClass.DxfName != "INSERT") continue;
                    var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    var relation = Drawing.ReadRelation(block, tr);
                    if (relation == null)
                    {
                        if (!block.ExtensionDictionary.IsNull &&
                            ((DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead)).Contains("H2_TEST_OTHER_DATA"))
                        {
                            var labels = block.AttributeCollection.Cast<ObjectId>()
                                .Select(label => (AttributeReference)tr.GetObject(label, OpenMode.ForRead)).ToArray();
                            Require(labels.Length == 2 && labels[0].TextString == "1.50%" &&
                                labels[1].TextString == "10.00 m" && labels.All(label => label.ColorIndex == 7), "detached labels saved in DWG");
                            detached++;
                        }
                        continue;
                    }
                    Require(Drawing.Owns(block, relation, settings), "reopened owner");
                    Require(relation.PlotFactor == 200 && !settings.ShowLengthUnit && relation.ShowLengthUnit == true, "reopened scale and unit policy");
                    Require(relation.SlopeOverride == "7.25" && relation.LengthOverride == "12.3" &&
                        relation.ShowSlope && relation.ShowDistance == 1 && relation.Style != null, "reopened annotation overrides");
                    Require(Math.Abs(settings.WidthFactor - 0.58) < 1e-10, "reopened settings width");
                    Require(settings.Layer == "H2_TEST_DIM" && settings.ArrowStyle == 2 && settings.ArrowMm == 4 &&
                        settings.Gap == 0.35, "reopened layer, arrow and gap settings");
                    Require(Drawing.Source(tr, space.ObjectId, relation.A.Id) is DBPoint &&
                        Drawing.Source(tr, space.ObjectId, relation.B.Id) is DBPoint, "reopened soft pointers");
                    var att = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().First(), OpenMode.ForRead);
                    var length = (AttributeReference)tr.GetObject(block.AttributeCollection.Cast<ObjectId>().Last(), OpenMode.ForRead);
                    Require(att.TextString == "7.25%" && att.ColorIndex == 1 &&
                        length.TextString == "12.3 m" && length.ColorIndex == 1, "last known values after reopen");
                    found++;
                }
                Require(found == 1 && detached == 1, "reopened associated and detached annotations");
            }
            doc.Editor.WriteMessage("\nH2_REOPEN_OK");
        }
        catch (System.Exception ex)
        {
            doc.Editor.WriteMessage("\nH2_REOPEN_FAIL " + ex);
        }
    }

    private static void CheckSettingsMemory()
    {
        string path = Path.Combine(Path.GetDirectoryName(typeof(Smoke).Assembly.Location), Guid.NewGuid() + ".xml");
        var settings = new Settings
        {
            ModelM = 1, ElevationM = 0.001, RelativeZero = -4.25,
            Scale = 250, PaperMm = 3.2, WidthFactor = 0.64,
            Layer = "H2_TEST_DIM", ArrowStyle = 4, ArrowMm = 4.2, Gap = 0.35,
            Decimals = 3, ShowDistance = true, ShowLengthUnit = false, TextStyle = "_TCH_DIM", DatumMode = 1
        };
        try
        {
            Require(SettingsMemory.Load(path) == null, "unconfigured profile");
            SettingsMemory.Save(path, settings);
            var read = SettingsMemory.Load(path);
            Require(read != null && read.DrawingId != settings.DrawingId &&
                read.ModelM == settings.ModelM && read.ElevationM == settings.ElevationM &&
                read.RelativeZero == settings.RelativeZero && read.Scale == settings.Scale && read.PaperMm == settings.PaperMm &&
                read.WidthFactor == settings.WidthFactor && read.Layer == settings.Layer && read.ArrowStyle == settings.ArrowStyle &&
                read.ArrowMm == settings.ArrowMm && read.Gap == settings.Gap && read.Decimals == settings.Decimals &&
                read.ShowDistance == settings.ShowDistance && !read.ShowLengthUnit && read.TextStyle == settings.TextStyle && read.DatumMode == settings.DatumMode,
                "remembered settings for a new drawing");
            var legacy = System.Xml.Linq.XElement.Load(path);
            legacy.Element("ShowLengthUnit").Remove();
            legacy.Save(path);
            Require(SettingsMemory.Load(path).ShowLengthUnit, "legacy profile keeps units");
            settings.RelativeZero = null;
            settings.Gap = 0.25;
            SettingsMemory.Save(path, settings);
            read = SettingsMemory.Load(path);
            Require(read != null && read.RelativeZero == null && read.Gap == 0.25, "updated profile");
            File.WriteAllText(path, "<H2SlopeSettings version=\"1\"/>");
            Require(SettingsMemory.Load(path) == null, "unreadable profile falls back");
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [CommandMethod("H2SMOKEPICK")]
    public void PickLinked()
    {
        var db = CadApp.DocumentManager.MdiActiveDocument.Database;
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var model = (BlockTableRecord)tr.GetObject(Drawing.ModelSpace(db), OpenMode.ForRead);
            var live = model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "INSERT")
                .Select(id => (BlockReference)tr.GetObject(id, OpenMode.ForRead))
                .Single(block => Drawing.ReadRelation(block, tr) != null);
            linkedHandle = live.Handle;
        }
    }

    [CommandMethod("H2SMOKEDETACHED", CommandFlags.NoUndoMarker)]
    public void CheckDetached() { CheckCommand(false); }

    [CommandMethod("H2SMOKEUNDO", CommandFlags.NoUndoMarker)]
    public void CheckUndo() { CheckCommand(true); }

    private static void CheckCommand(bool linked)
    {
        var doc = CadApp.DocumentManager.MdiActiveDocument;
        var db = doc.Database;
        try
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(db.GetObjectId(false, linkedHandle, 0), OpenMode.ForRead);
                Require((Drawing.ReadRelation(block, tr) != null) == linked, "detach command and undo");
            }
            doc.Editor.WriteMessage(linked ? "\nH2_UNDO_OK" : "\nH2_DETACH_OK");
        }
        catch (System.Exception ex)
        {
            doc.Editor.WriteMessage("\nH2_DETACH_FAIL " + ex);
        }
    }

    private static ObjectId AddPoint(BlockTableRecord model, Transaction tr, double x)
    {
        var point = new DBPoint(new Point3d(x, 0, 0));
        var id = model.AppendEntity(point);
        tr.AddNewlyCreatedDBObject(point, true);
        return id;
    }

    private static void Require(bool condition, string label)
    {
        if (!condition)
            throw new System.Exception("Assertion failed: " + label);
    }
}
