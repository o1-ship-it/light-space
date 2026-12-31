using System;
using System.Drawing;
using System.IO;
using System.Linq;

namespace LightSpace
{
    // The only extra network scope offered here is for human verification.
    // Neither this list nor its selection comes from a site or an MCP argument.
    internal static class VerificationScope
    {
        private const string Origin = "https://www.baidu.com/";
        private const string Challenge = "bioc-static.cdn.bcebos.com";
        private static readonly string[] Assets = {
            Challenge, "banti-static.cdn.bcebos.com", "seccaptcha-gs.baidu.com",
            "seccaptcha-1.baidu.com", "bioc-captcha.cdn.bcebos.com",
            "bioc-captcha-su-standby.cdn.bcebos.com", "banti.baidu.com"
        };

        internal static bool Supports(string[] pages)
        {
            return pages != null && pages.Length == 1 &&
                (String.Equals(pages[0],Origin,StringComparison.OrdinalIgnoreCase) ||
                 String.Equals(pages[0],Origin.TrimEnd('/'),StringComparison.OrdinalIgnoreCase));
        }

        internal static string[] Endpoints(string[] pages)
        {
            if (!Supports(pages)) throw new LiveFailure("scope");
            return pages.Concat(Assets.Select(host => "https://" + host + "/")).ToArray();
        }

        internal static string Notice(string[] pages)
        {
            return "百度搜索可能要求你本人验证。快捷批准包含以下 HTTPS 主机。\r\n\r\n" +
                String.Join("\r\n", Endpoints(pages).Skip(1)) +
                "\r\n\r\n可加载这些主机的资源和脚本。验证页仅供本人接管，助手不能查看或操作。\r\n" +
                "查看清单不代表授权。仅需起始站点时可选择手动设置。";
        }

        internal static bool IsChallenge(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.IdnHost == Challenge && uri.Port == 443 && uri.UserInfo == "" &&
                uri.AbsolutePath == "/pages/ds_svcp.html";
        }
    }

    internal sealed partial class WebSurface
    {
        internal readonly bool LocalVerification;
        internal static string ChallengeFailure(bool local,bool broad,bool embedded,bool failed)
        {
            if (!local) return broad ? "verification_unavailable" : "verification_scope";
            return failed ? "navigation" : embedded ? "scope" : "verification_required";
        }

        internal string FailedNavigation(string url)
        {
            if (VerificationScope.IsChallenge(url)) return ChallengeFailure(LocalVerification,route.PublicHttps,false,true);
            return route.Permitted(url) ? "navigation" : "redirect_scope";
        }

        // UI only. A fresh document, a redirect or an error page invalidates the view.
        private string VerifyDocument(string expected)
        {
            if (!LocalVerification || !Valid || chromium == null) throw new LiveFailure("scope");
            var frame = ChromeFrame();
            string loader = Wire.Field(frame, "loaderId") as string;
            if (Wire.Field(frame, "unreachableUrl") != null) throw new LiveFailure("navigation");
            if (String.IsNullOrEmpty(loader) || !VerificationScope.IsChallenge(frame["url"] as string) ||
                expected != null && loader != expected) throw new LiveFailure("verification_left");
            return loader;
        }

        internal Bitmap LocalView(out string document)
        {
            document = VerifyDocument(null);
            var result = chromium.Call("Page.captureScreenshot", new { format = "png", fromSurface = true });
            VerifyDocument(document);
            using (var stream = new MemoryStream(AgentProtocol.Bytes(result["data"], 6 * 1024 * 1024)))
            using (var image = new Bitmap(stream))
            {
                if (image.Size != new Size(1152,800)) throw new LiveFailure("pixels");
                return new Bitmap(image);
            }
        }

        // Forward only actual local gestures to this tab. No host input, synthetic
        // trajectory, automatic response, saved image or remotely callable method.
        internal void LocalGesture(string document, string type, Point at, Func<bool> current)
        {
            if (String.IsNullOrEmpty(document) || at.X < 0 || at.X >= 1152 || at.Y < 0 || at.Y >= 800 ||
                type != "mousePressed" && type != "mouseMoved" && type != "mouseReleased")
                throw new LiveFailure("scope");
            VerifyDocument(document);
            if (current==null || !current()) throw new LiveFailure("expired");
            chromium.Call("Input.dispatchMouseEvent", new { type, x=at.X, y=at.Y, button="left",
                buttons=type=="mouseReleased" ? 0 : 1, clickCount=type=="mouseMoved" ? 0 : 1 });
        }
    }
}
