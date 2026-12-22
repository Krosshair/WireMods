using System;
using System.Reflection;
using HarmonyLib;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private static class HoverTimer
        {
            // The game's hover timer on its private per-nameplate record, read
            // through a compiled getter (no reflection while playing). Made on
            // first use: as a static field it would depend on which file the
            // compiler happens to set up first.
            private static Func<object, float> _read;
            private static bool _made;
            internal static Func<object, float> Read
            {
                get
                {
                    if (!_made)
                    {
                        _made = true;
                        _read = Make();
                    }
                    return _read;
                }
            }

            private static Func<object, float> Make()
            {
                try
                {
                    FieldInfo field = HudDataType != null ? AccessTools.Field(HudDataType, "m_hoverTimer") : null;
                    if (field == null) return null;
                    var p = System.Linq.Expressions.Expression.Parameter(typeof(object), "record");
                    var body = System.Linq.Expressions.Expression.Field(
                        System.Linq.Expressions.Expression.Convert(p, HudDataType), field);
                    return System.Linq.Expressions.Expression.Lambda<Func<object, float>>(body, p).Compile();
                }
                catch (Exception) { return null; }
            }
        }
    }
}
