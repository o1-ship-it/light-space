using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class ApplicationTests
    {
        // Pure parsing and scope tests. No Qt, desktop, application or account needed.
        internal static int WidgetProtocol()
        {
            foreach (bool changed in new[]{false,true})
                foreach (bool due in new[]{false,true})
                {
                    Check(!WorkView.ShouldRefresh(true,false,false,changed,due),"Implicit app capture");
                    Check(!WorkView.ShouldRefresh(true,true,true,changed,due),"Observation while paused");
                    Check(WorkView.ShouldRefresh(true,false,true,changed,due)==due,"Local follow cadence");
                    Check(WorkView.ShouldRefresh(false,false,false,changed,due)==changed,"Lost static preview");
                }
            string id=Guid.NewGuid().ToString("N");
            var request=new Map {{"workspace_id",id}};
            Check(Operation.Valid("capture_workspace",request),"Legacy capture rejected");
            foreach (var flag in new[]{false,true})
            {
                request["canvas_only"]=flag;
                Check(Operation.Valid("capture_workspace",request) && request.Count==2,
                      "Scene option changed its input");
                Check(!Operation.Valid("capture_window",request),"Scene flag on window capture");
            }
            foreach (var junk in new object[]{null,"true",1,0,1.0,new object[0]})
            {
                request["canvas_only"]=junk;
                Check(!Operation.Valid("capture_workspace",request),"Non-boolean crop accepted");
            }
            request["canvas_only"]=true;
            request["hwnd"]=1;
            Check(!Operation.Valid("capture_workspace",request),"External HWND accepted");
            var size=new Size(64,40);
            string body;
            using (var pixels=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppRgb))
            {
                pixels.SetPixel(6,17,Color.Blue);
                body=AgentProtocol.PackPixels(size,pixels);
            }
            string start="LSC1|"+id+"|", header=start+"11|13|64|40|";
            Rectangle area;
            string token;
            using (var img=NativeSurface.ParseScene(header+body,new Size(75,53),out area,out token))
                Check(img.Size==size && img.GetPixel(6,17).ToArgb()==Color.Blue.ToArgb() &&
                    token==id && area==new Rectangle(11,13,64,40),"Wrong scene bounds or bytes");
            foreach(string invalid in new[]{
                "LSC2|"+id+"|0|0|64|40|","LSC1|"+Guid.Empty.ToString("N")+"|0|0|64|40|",
                "LSC1|bad|0|0|64|40|",start+"12|13|64|40|",start+"11|14|64|40|",
                start+"11|13|63|40|",start+"-1|0|64|40|",start+"0|1|4096|4096|",
                start+"0|2147483648|64|40|",start+"0|0|0|40|",start+"0|0|64|40|extra|",start})
            {
                bool refused=false;
                try { using (NativeSurface.ParseScene(invalid+body,new Size(75,53),out area,out token)) {} }
                catch (LiveFailure) { refused=true; }
                catch (InvalidDataException) { refused=true; }
                catch (FormatException) { refused=true; }
                Check(refused,"Invalid scene accepted");
            }
            foreach (var bad in new[]{-1,0,1,4,7})
            {
                bool refused=false;
                try { WidgetRuntime.Stage("",bad); }
                catch(LiveFailure ex){ refused=ex.Code=="qt_runtime"; }
                Check(refused,"Unknown plug-in accepted");
            }
            foreach(var unsupported in new[]{ new Options{Kind=SpaceKind.Application,Widgets=5,
                    UseAgent=false,Program=ApplicationChannel.Drawing},
                new Options{Kind=SpaceKind.Note,Widgets=6,UseAgent=true},
                new Options{Kind=SpaceKind.Application,Widgets=5,UseAgent=true,Program=ApplicationChannel.Demo}})
            {
                bool denied=false;
                try { using (new Workspace(unsupported)) {} }
                catch (LiveFailure ex) { denied=ex.Code=="scope"; }
                Check(denied,"Widget extension in incompatible task");
            }
            Console.WriteLine("PASS optional canvas schema, bounded geometry, Qt mode and legacy capture");
            return 0;
        }
    }
}
