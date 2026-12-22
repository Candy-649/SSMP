using System;
using System.Collections.Concurrent;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Runs the parts of what is set up or taken down, or of what runs over and over, one after another, each on its own: a
/// part that throws is told in the log, and the parts after it run all the same. Without it, one part that threw left
/// every part after it undone: the effects of the teammates' moves threw as the mod started, and nothing after them was
/// set up, so that nobody could connect (USER 12-18 "更何况是启动mod这么敏感的阶段，肯定不能一抛出错误就炸啊", "要try catch
/// 是很正常的啊").
/// </summary>
internal static class PartSteps {
    /// <summary>
    /// How often each error came of what runs over and over, by its type and where it was thrown (see
    /// <see cref="Tell"/>), whichever of many things was at hand then.
    /// </summary>
    private static readonly ConcurrentDictionary<string, int> Times = new();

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

    /// <summary>
    /// Runs one part of what runs over and over, as in each frame (see <see cref="Tell"/>).
    /// </summary>
    /// <param name="what">What the part does, for the log.</param>
    /// <param name="part">The part.</param>
    public static void RunOver(string what, Action part) {
        try {
            part();
        } catch (Exception e) {
            Tell(what, e);
        }
    }

    /// <summary>
    /// Tells in the log that something threw that runs over and over, as in each frame or at each step of a creature:
    /// each error the first time with all of it, and after that only how often it came, at every tenfold, as what
    /// throws once usually throws each time. Told one error alone for good, whatever it was, a part said nothing of any
    /// other that came after it.
    /// </summary>
    /// <param name="what">What could not be done, as in "sync a lift".</param>
    /// <param name="error">The error.</param>
    public static void Tell(string what, Exception error) {
        var times = Times.AddOrUpdate($"{error.GetType()}|{error.StackTrace}", 1, (_, before) => before + 1);
        if (times == 1) {
            Logger.Error($"Could not {what}, and the rest goes on without it:\n{error}");
        } else if (times is 10 or 100 or 1000 or 10000 or 100000 or 1000000) {
            Logger.Error($"Could not {what}, {times} times now: {error.GetType().Name}: {error.Message}");
        }
    }
}
