using System;

namespace LightSpace
{
    // Send only a closed set of reason codes across the identity boundary.
    // Never forward URL text, server messages, addresses, cookies or headers.
    internal sealed class ReaderFailure : InvalidOperationException
    {
        internal readonly string Reason;
        internal ReaderFailure(string code) : base(Describe(code)) { Reason = code; }

        private static string Describe(string code)
        {
            switch (code)
            {
                case "dns": return "无法解析该公开网址。";
                case "blocked": return "资料地址指向本机、内网或特殊地址，已拒绝访问。";
                case "synthetic": return "域名返回保留地址，已拒绝直连。若你正在使用可信的本机代理，可在创建任务时单独勾选。";
                case "endpoint": return "连接地址不符合本次授权。";
                case "redirect": return "请直接提供最终网页地址。阅读器不会跟随重定向。";
                case "format": return "只支持 HTML 网页和纯文本。";
                case "size": return "网页正文超过 2 MiB。";
                case "certificate": return "HTTPS 证书或安全连接校验未通过。";
                case "proxy": return "本机代理不可用或要求验证。轻境不会提供登录凭据或改用直连。";
                case "http": return "网站未返回可读的成功响应。请确认资料公开且无需登录。";
                case "empty": return "静态阅读未找到正文，网页可能需要登录或运行脚本。";
                default: return "读取网址失败，请确认网络和页面可用。";
            }
        }
    }
}
