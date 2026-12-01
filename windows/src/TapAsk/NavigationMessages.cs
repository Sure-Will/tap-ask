using TapAsk.Core;

namespace TapAsk;

internal static class NavigationMessages
{
    public static string Kind(NavigationDecision decision) =>
        decision == NavigationDecision.Browser ? "blocked-external" : "blocked";

    public static string Blocked(NavigationDecision decision, string host, string providerName) =>
        decision == NavigationDecision.Browser
            ? $"请右键链接，在浏览器中打开\n{host}"
            : $"已拦截 {host}\nTapAsk 只打开 {providerName} 和常见登录页";
}
