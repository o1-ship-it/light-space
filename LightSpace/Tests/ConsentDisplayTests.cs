using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LightSpace
{
    internal static partial class PermissionTests
    {
        // No manager, MCP listener or OS notifications. Exercise the real setup
        // panel only on a fresh non-input desktop with a disposable catalog.
        private sealed class OfferFixture : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        internal static int ApprovalDisplay(string key,int dpi,StreamWriter log)
        {
            DesktopNative.VerifyDesktop(PrivateDesktop.Name(key));
            if (DesktopNative.DefaultDesktop()) throw new InvalidOperationException();
            var dir=PrivateDesktop.Output(key);
            var file=Path.Combine(dir,"synthetic-library");
            var catalog=new AppLibrary(file);
            string path=@"C:\Synthetic\"+new string('w',170)+@"\Code.exe";
            var sha=new string('1',64);
            catalog.Add(new AppEntry("双文件",path,sha,pythonProject:true));
            catalog.Add(new AppEntry("旧文档",path,sha));
            catalog.Add(new AppEntry("绘制",path,sha,widgets:5));
            Ui.Start(dpi/100f);
            try
            {
                using(var screen=new OfferFixture { AutoScaleMode=AutoScaleMode.None,ShowInTaskbar=false,
                    StartPosition=FormStartPosition.Manual,Location=new Point(4,4),ClientSize=Ui.Size(655,382) })
                using(var scope=new SetupRequest(null,catalog) { Dock=DockStyle.Fill })
                {
                    screen.Controls.Add(scope);
                    screen.Show();
                    var target=Field<TextBox>(scope,"target");
                    var button=Field<ActionButton>(scope,"choose");
                    var consent=Field<CheckBox>(scope,"currentConsent");
                    foreach(var alias in new[]{"双文件","旧文档","绘制"})
                    foreach(bool agent in new[]{true,false})
                    {
                        var data=new Map {{"mode","application"},{"purpose","检查目标、账户和权限"},
                            {"execution_mode",agent?"independent":"current_user"},{"require_agent",agent},
                            {"app_name",alias},{"prepare",true},{"permissions",new object[]{"read"}},{"duration_minutes",3}};
                        var offer=new Proposal(data);
                        scope.UpdateRequest(new Snapshot {Request=offer,Code="F10DA82C",PairSeconds=90});
                        screen.Refresh();
                        var selected=Field<AppEntry>(scope,"match");
                        Check(selected!=null && selected.Name==alias && target.Text==selected.Offer(agent) &&
                            target.ReadOnly && target.Visible && target.SelectionStart==0,"Offer mismatch "+alias);
                        bool unavailable=!agent && alias!="旧文档";
                        Check(button.Visible && button.Enabled==agent && consent.Visible==(!agent && !unavailable) &&
                            !consent.Checked,"Wrong consent state "+alias);
                        if (unavailable) ReviewMustFail(()=>selected.Launch(offer));
                        else
                        {
                            var options=selected.Launch(offer);
                            Check(options.UseAgent==agent && options.PythonProject==(alias=="双文件") &&
                                (options.Widgets==5)==(alias=="绘制"),"Offered and actual launch differ");
                        }
                        if (agent && alias!="绘制")
                        {
                            int index=target.Text.IndexOf("清除",StringComparison.Ordinal);
                            var where=target.GetPositionFromCharIndex(index+2);
                            Check(index>0 && where.X>0 && where.X<target.ClientSize.Width &&
                                target.Text.Contains("LightSpace.txt")==(alias=="旧文档") &&
                                target.Text.Contains("main.py 和 input.txt")==(alias=="双文件"),
                                "File scope clipped or ambiguous at "+dpi);
                        }
                        using (var bmp=new Bitmap(scope.Width,scope.Height))
                        {
                            scope.DrawToBitmap(bmp,scope.ClientRectangle);
                            bmp.Save(Path.Combine(dir,alias+(agent?"-agent":"-current")+".png"));
                        }
                    }
                    log.WriteLine("PASS narrow start panel at "+dpi+"%, both document aliases, Qt and current-user conflicts");
                    screen.Close();
                }
                return 0;
            }
            finally { Ui.Release(); File.Delete(file); }
        }
    }
}
