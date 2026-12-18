using System;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Runs the parts of what is set up or taken down one after another, each on its own: a part that throws is told in the
/// log, and the parts after it run all the same. Without it, one part that threw left every part after it undone: the
/// effects of the teammates' moves threw as the mod started, and nothing after them was set up, so that nobody could
/// connect (USER 12-18 "更何况是启动mod这么敏感的阶段，肯定不能一抛出错误就炸啊", "要try catch是很正常的啊").
/// </summary>
internal static class PartSteps {
    /// <summary>
    /// Runs one part, and tells in the log if it throws rather than leaving the parts after it undone.
    /// </summary>
    /// <param name="what">What the part does, for the log, as in "could not set up the map".</param>
    /// <param name="part">The part.</param>
    public static void Run(string what, Action part) {
        try {
            part();
        } catch (Exception e) {
            Logger.Error($"Could not {what}, and the rest of the mod went on without it:\n{e}");
        }
    }
}
