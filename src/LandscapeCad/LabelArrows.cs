using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    public enum LabelArrow { Dot, Arrow, Cross, Tick, None }

    internal static class LabelArrows
    {
        internal static readonly (LabelArrow Style, string Text)[] Choices =
        {
            (LabelArrow.Arrow, "箭头"), (LabelArrow.Dot, "点"), (LabelArrow.Cross, "十字"),
            (LabelArrow.Tick, "短斜线"), (LabelArrow.None, "无")
        };

        internal static ObjectId Resolve(Database db, Transaction tx, LabelArrow style)
        {
            switch (style)
            {
                case LabelArrow.Arrow: return ObjectId.Null;
                case LabelArrow.Cross: return Cross(db, tx);
                case LabelArrow.Tick: return Standard(db, "_OBLIQUE");
                case LabelArrow.None: return Standard(db, "_NONE");
                default: return Standard(db, "_DOT");
            }
        }

        internal static double Size(ProjectSettings settings) =>
            settings.ModelTextHeight * (settings.ArrowStyle == LabelArrow.Dot ? 0.35 : 0.7);

        private static ObjectId Standard(Database db, string name)
        {
            return CadHost.Arrow(db,name);
        }

        private static ObjectId Cross(Database db, Transaction tx)
        {
            const string name = "-0LS_标注_十字";
            var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (blocks.Has(name)) return blocks[name];
            blocks.UpgradeOpen();
            var cross = new BlockTableRecord { Name = name };
            var id = blocks.Add(cross);
            tx.AddNewlyCreatedDBObject(cross, true);
            const double arm = 0.25;
            Drawing.Append(cross, tx, new Line(new Point3d(-arm, 0, 0), new Point3d(arm, 0, 0)) { ColorIndex = 0 }, db.LayerZero);
            Drawing.Append(cross, tx, new Line(new Point3d(0, -arm, 0), new Point3d(0, arm, 0)) { ColorIndex = 0 }, db.LayerZero);
            return id;
        }
    }
}
