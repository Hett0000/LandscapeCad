using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.PlottingServices;

namespace CadPlugins.LandscapeCad
{
    internal enum PlotQuality { Device, Low, Medium, High }

    // Job-local settings. Never modify the drawing's layout or a user's PC3.
    internal sealed class PlotQualityProfile:IDisposable
    {
        readonly PlotQuality quality;
        readonly string directory;
        internal readonly string Configuration;
        internal readonly int VectorDpi,RasterDpi;

        internal PlotQualityProfile(PrintPlan plan,string sharedConfiguration=null)
        {
            Configuration=sharedConfiguration??plan.Device;
            quality=plan.Quality;
            if(quality==PlotQuality.Device)return;
            VectorDpi=quality==PlotQuality.Low?400:quality==PlotQuality.High?2400:1200;
            RasterDpi=quality==PlotQuality.Low?200:quality==PlotQuality.High?600:400;
            // A Core Console worker borrows the parent job's already registered PC3.
            if(!plan.Pdf||sharedConfiguration!=null)return;
            foreach(PlotConfigInfo entry in PlotConfigManager.Devices){
                if(!string.Equals(entry.DeviceName,plan.Device,StringComparison.OrdinalIgnoreCase))continue;
                var path=entry.FullPath;
                if(!File.Exists(path))break;
                string text=ReadProfile(path);
                if(text==null||!text.Contains("canonical_model_name=\"pdf")||!text.Contains("Autodesk ePlot"))break;
                // Use the selected device's own media, PMP, fonts, layer and line settings.
                var adjusted=Adjust(text);
                if(adjusted==text)break;
                // The validator requires a registered plotter directory. Keep relative
                // PMP references intact, using a unique throwaway file beside the PC3.
                directory=Path.GetDirectoryName(path);
                Configuration=Path.Combine(directory,"LandscapeCad-"+Guid.NewGuid().ToString("N")+".pc3");
                WriteProfile(Configuration,adjusted);
                try{RefreshProfiles();}
                catch{Dispose();throw;}
                break;
            }
        }

        internal void Apply(PlotSettings settings)
        {
            if(quality==PlotQuality.Device)return;
            settings.ShadePlotResLevel=ShadePlotResLevel.Custom;
            settings.ShadePlotCustomDpi=(short)RasterDpi;
        }

        string Adjust(string text)
        {
            string vector=VectorDpi.ToString(),raster=RasterDpi.ToString();
            string Set(string value,string key,string number)=>Regex.Replace(value,
                @"(?m)(^[ \t]*name="""+key+@"\r?\n[ \t]*value=)[^\r\n]+",m=>m.Groups[1].Value+number);
            text=Regex.Replace(text,@"(?m)(^[ \t]*(?:phys|effective)_resolution_[xy]=)[^\r\n]+",m=>m.Groups[1].Value+vector+".0");
            text=Set(text,"Hardcopy_Resolution",vector);
            text=Set(text,"Gradient_Limit",vector);
            text=Set(text,"Raster_Limit",raster);
            text=Set(text,"Monochrome_Raster_Limit",raster);
            return Set(text,"Create_Bookmarks","TRUE");
        }

        // PC3 v1 uses a length-prefixed zlib payload. A byte-preserving encoding
        // keeps localized names intact without guessing the source code page.
        const string Header="PIAFILEVERSION_2.0,PC3VER1,compress\r\npmzlibcodec";
        static readonly Encoding Bytes=Encoding.GetEncoding(28591);
        internal static string ReadProfile(string path)
        {
            using(var input=File.OpenRead(path))
            using(var reader=new BinaryReader(input)){
                if(input.Length<66||Bytes.GetString(reader.ReadBytes(48))!=Header)return null;
                reader.ReadUInt32();
                int size=reader.ReadInt32();
                if(size<=0||size>16777216||reader.ReadInt32()!=input.Length-60||reader.ReadByte()!=0x78)return null;
                reader.ReadByte();
                var raw=new byte[size];
                using(var z=new DeflateStream(input,CompressionMode.Decompress)){
                    for(int i=0;i<size;){
                        int n=z.Read(raw,i,size-i);
                        if(n==0)return null;
                        i+=n;
                    }
                    if(z.ReadByte()!=-1)return null;
                }
                return Bytes.GetString(raw);
            }
        }

        static uint Adler32(byte[] bytes)
        {
            uint a=1,b=0;
            foreach(byte v in bytes){a=(a+v)%65521;b=(b+a)%65521;}
            return (b<<16)|a;
        }

        internal static void WriteProfile(string path,string text)
        {
            var raw=Bytes.GetBytes(text);
            using(var buffer=new MemoryStream()){
                buffer.WriteByte(0x78);buffer.WriteByte(0x9c);
                using(var z=new DeflateStream(buffer,CompressionLevel.Optimal,true))z.Write(raw,0,raw.Length);
                uint sum=Adler32(raw);
                for(int n=24;n>=0;n-=8)buffer.WriteByte((byte)(sum>>n));
                var packed=buffer.ToArray();
                using(var writer=new BinaryWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write))){
                    writer.Write(Bytes.GetBytes(Header));
                    writer.Write(Adler32(packed));writer.Write(raw.Length);writer.Write(packed.Length);writer.Write(packed);
                }
            }
        }

        internal static void RefreshProfiles()
        {
            PlotConfigManager.RefreshList(RefreshCode.RefreshPC3DevicesList);
            using(var ps=new PlotSettings(true))PlotSettingsValidator.Current.RefreshLists(ps);
        }

        public void Dispose()
        {
            if(directory==null)return;
            try{File.Delete(Configuration);RefreshProfiles();}
            catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(ex.Message);}
        }
    }
}
