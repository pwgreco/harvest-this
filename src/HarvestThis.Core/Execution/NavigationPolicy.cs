using HarvestThis.Core.Safety;

namespace HarvestThis.Core.Execution;

/// <summary>
/// Decides whether an in-browser navigation that the *page* started (a redirect, script navigation
/// or link) may proceed. Our own navigations already passed <see cref="SafetyFilter"/>. This
/// catches the page sending us to an ad click endpoint, a blocklisted topic, or a non-web scheme
/// (guardrails 1, 3 and 5).
/// </summary>
public static class NavigationPolicy
{
    public static bool Allow(Uri target, SafetyFilter safety)
    {
        if (target.Scheme != Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttp)
        {
            return target.Scheme == "about"; // about:blank is harmless; mailto:, ms-windows-store:, file: etc. are not
        }

        return safety.IsAllowed(new NoiseAction(NoiseKind.Visit, target, "navigation"));
    }
}
