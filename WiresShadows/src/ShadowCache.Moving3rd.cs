using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        // Things another mod flies through the air (Wire's Stackify's items on their way to a
        // chest): shadowed like dropped items for as long as they exist. Stackify finds this by name.
        private sealed class Flyer { internal GameObject Go; internal Renderer[] Renderers; }
        private static readonly List<Flyer> Flyers = new List<Flyer>();

        internal static void ShadowFlying(GameObject go)
        {
            Flyers.RemoveAll(f => f.Go == null);
            if (go != null) Flyers.Add(new Flyer { Go = go, Renderers = go.GetComponentsInChildren<Renderer>(true) });
        }

        private void AddFlyerGroups(Vector3 cam, float far2)
        {
            for (int i = Flyers.Count - 1; i >= 0; i--)
            {
                Flyer f = Flyers[i];
                if (f.Go == null)
                {
                    Flyers.RemoveAt(i);
                    _dropChangedFrame = Time.frameCount; // its shadow goes the same frame
                    continue;
                }
                Bounds b = default;
                bool any = false;
                foreach (Renderer r in f.Renderers)
                {
                    if (r == null || !r.enabled) continue;
                    if (any) b.Encapsulate(r.bounds); else { b = r.bounds; any = true; }
                }
                if (!any || (b.center - cam).sqrMagnitude > far2) continue;
                _dropChangedFrame = Time.frameCount; // in flight: redrawn every frame
                AddGroup(b.center, b.extents.magnitude, Time.frameCount, false, f.Renderers, true, KindDrop);
            }
        }
    }
}
