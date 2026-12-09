using System.Collections.Generic;

namespace WiresShadows
{
    internal sealed class MeshWaitQueue<TRoot,TMesh>
    {
        private sealed class Waiters
        {
            internal readonly List<TRoot> Order = new List<TRoot>();
            internal readonly HashSet<TRoot> Seen = new HashSet<TRoot>();
        }
        private readonly Dictionary<TMesh,Waiters> byMesh = new Dictionary<TMesh,Waiters>();
        private readonly Dictionary<TRoot,List<TMesh>> byRoot = new Dictionary<TRoot,List<TMesh>>();
        private readonly Stack<List<TMesh>> free = new Stack<List<TMesh>>();
        internal int Roots => byRoot.Count;
        internal void Wait(TRoot root,TMesh mesh)
        {
            if(!byRoot.TryGetValue(root,out List<TMesh> deps))
            {
                deps=free.Count==0?new List<TMesh>(2):free.Pop();
                byRoot.Add(root,deps);
            }
            if(deps.Contains(mesh))return;
            deps.Add(mesh);
            if(!byMesh.TryGetValue(mesh,out Waiters waiters))
                byMesh.Add(mesh,waiters=new Waiters());
            if(waiters.Seen.Add(root))waiters.Order.Add(root);
        }
        internal void Cancel(TRoot root)
        {
            if(!byRoot.TryGetValue(root,out List<TMesh> deps))return;
            byRoot.Remove(root);deps.Clear();free.Push(deps);
        }
        internal void Complete(TMesh mesh,System.Action<TRoot> ready,bool invalidated=false)
        {
            if(!byMesh.TryGetValue(mesh,out Waiters waiters))return;
            byMesh.Remove(mesh);
            foreach(TRoot root in waiters.Order)
            {
                if(!byRoot.TryGetValue(root,out List<TMesh> deps)||!deps.Remove(mesh))continue;
                if(!invalidated && deps.Count!=0)continue;
                Cancel(root);
                ready(root);
            }
        }
        internal void Clear(){byMesh.Clear();byRoot.Clear();free.Clear();}
    }
}
