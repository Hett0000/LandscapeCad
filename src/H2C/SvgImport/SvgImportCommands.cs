using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(CadPlugins.SvgImport.SvgImportCommands))]

namespace CadPlugins.SvgImport
{
    public sealed class SvgImportCommands : IExtensionApplication
    {
        public void Initialize()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null)
            {
                document.Editor.WriteMessage(
                    "\nSVG Import loaded. Enter SVGIMPORT or IMPORTSVG.");
            }
        }

        public void Terminate()
        {
        }

        [CommandMethod("SVGIMPORT", CommandFlags.Modal)]
        public void SvgImport()
        {
            RunImport();
        }

        [CommandMethod("IMPORTSVG", CommandFlags.Modal)]
        public void ImportSvg()
        {
            RunImport();
        }

        private static void RunImport()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
            {
                return;
            }

            var editor = document.Editor;
            var fileOptions = new PromptOpenFileOptions("\nSelect an SVG file to import:")
            {
                Filter = "Scalable Vector Graphics (*.svg)|*.svg|All files (*.*)|*.*",
                DialogCaption = "Import SVG",
                PreferCommandLine = false,
                SearchPath = true,
                AllowUrls = false
            };
            var fileResult = editor.GetFileNameForOpen(fileOptions);
            if (fileResult.Status != PromptStatus.OK)
            {
                return;
            }

            SvgDrawing drawing;
            try
            {
                editor.WriteMessage("\nParsing SVG...");
                drawing = SvgParser.Load(fileResult.StringResult);
            }
            catch (System.Exception ex)
            {
                editor.WriteMessage("\nSVG import failed: " + ex.Message);
                return;
            }

            var pointResult = editor.GetPoint("\nSpecify insertion point:");
            if (pointResult.Status != PromptStatus.OK)
            {
                return;
            }

            using (document.LockDocument())
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                try
                {
                    var result = AutoCadSvgWriter.Write(
                        document.Database,
                        editor,
                        transaction,
                        drawing,
                        fileResult.StringResult,
                        pointResult.Value);
                    transaction.Commit();

                    editor.WriteMessage("\nSVG imported as block: " + result.BlockName);
                    editor.WriteMessage(
                        "\nCreated " + result.StrokeEntities + " curve entities and "
                        + result.FillEntities + " solid fills.");
                    foreach (var warning in result.Warnings)
                    {
                        editor.WriteMessage("\nWarning: " + warning);
                    }
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\nSVG import failed; no objects were created: " + ex.Message);
                }
            }
        }
    }
}
