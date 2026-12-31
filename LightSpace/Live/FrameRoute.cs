using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;

namespace LightSpace
{
    internal sealed partial class NativeSurface
    {
        // Coordinates arrive in a later request. Pin the visible hierarchy in
        // hit-test order on both sides of rendering, including covered siblings.
        // These marks are independent of control inspection and Clear().
        private sealed class FrameRoute
        {
            internal readonly string Mark="LightSpace.Frame."+Guid.NewGuid().ToString("N");
            internal readonly List<FrameNode> Nodes=new List<FrameNode>();
            internal string Title;
            internal uint Process;
        }

        private sealed class FrameNode
        {
            internal IntPtr Handle, Parent;
            internal Rect Bounds, Client;
            internal Point Origin;
            internal bool Enabled;
            internal int Id;
            internal string Type;

            internal bool Same(FrameNode other)
            {
                return Handle==other.Handle && Parent==other.Parent && Enabled==other.Enabled &&
                    Id==other.Id && Type==other.Type && Origin==other.Origin &&
                    SameRect(Bounds,other.Bounds) && SameRect(Client,other.Client);
            }
        }

        private void ReleaseRoute(FrameRoute route)
        {
            if (route==null) return;
            for (int i=0;i<route.Nodes.Count;i++)
            {
                IntPtr h=route.Nodes[i].Handle;
                uint pid;
                if (DesktopNative.GetWindowThreadProcessId(h,out pid)!=0 && pid==route.Process &&
                    GetProp(h,route.Mark)==new IntPtr(i+1) && Own(h)) RemoveProp(h,route.Mark);
            }
            route.Nodes.Clear();
        }

        private void CheckFrameRoute(FrameRoute route,bool bind=false)
        {
            if (application.QtWidgets) return;
            var clock=Stopwatch.StartNew();
            uint pid;
            if (route==null || !Tagged(window) || DesktopNative.GetWindowThreadProcessId(window,out pid)==0)
                throw new LiveFailure("frame_target");
            if (bind)
            {
                route.Process=pid;
                route.Title=SelectionTitle(window);
            }
            else if (pid!=route.Process || !SameWindowTitle(route.Title)) throw new LiveFailure("frame_target");
            int visited=0,index=0;
            WalkRoute(route,window,IntPtr.Zero,0,bind,clock,ref visited,ref index);
            if (index!=route.Nodes.Count || !Tagged(window) || clock.ElapsedMilliseconds>200)
                throw new LiveFailure("frame_target");
        }

        private void WalkRoute(FrameRoute route,IntPtr h,IntPtr parent,int depth,bool bind,
            Stopwatch clock,ref int visited,ref int index)
        {
            uint pid;
            if (++visited>601 || depth>=24 || clock.ElapsedMilliseconds>200 ||
                DesktopNative.GetWindowThreadProcessId(h,out pid)==0 || pid!=route.Process ||
                (parent!=IntPtr.Zero && (GetAncestor(h,1)!=parent || !IsChild(window,h))))
                throw new LiveFailure("frame_target");
            if (!VisibleInTask(h)) return;
            var node=new FrameNode {Handle=h, Parent=parent, Enabled=IsWindowEnabled(h),
                Id=GetDlgCtrlID(h), Type=ClassOf(h)};
            if (node.Type.Length==0 || !GetWindowRect(h,out node.Bounds) ||
                !GetClientRect(h,out node.Client) || !ClientToScreen(h,ref node.Origin))
                throw new LiveFailure("frame_target");
            var stamp=new IntPtr(index+1);
            if (bind)
            {
                if (GetProp(h,route.Mark)!=IntPtr.Zero || !SetProp(h,route.Mark,stamp))
                    throw new LiveFailure("frame_target");
                route.Nodes.Add(node);
            }
            else if (index>=route.Nodes.Count || !route.Nodes[index].Same(node) || GetProp(h,route.Mark)!=stamp)
                throw new LiveFailure("frame_target");
            index++;
            // Hit() rejects these subtrees before visiting any child.
            if (Edit(node.Type) || node.Type.IndexOf("password",StringComparison.OrdinalIgnoreCase)>=0) return;
            for (var child=GetWindow(h,5);child!=IntPtr.Zero;child=GetWindow(child,2))
                WalkRoute(route,child,h,depth+1,bind,clock,ref visited,ref index);
        }
    }
}
