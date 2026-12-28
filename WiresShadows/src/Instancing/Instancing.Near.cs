using System;
using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    // Which batches have a part where. A light asks it which batches it needs to draw at all, so a torch
    // in an empty field doesn't issue the draws of the whole base. A cell counts the parts each batch has
    // in it, so a part comes and goes without anything being searched.
    internal static partial class Instancing
    {
        private const float NearCell=8f;
        private const int NearLimit=1<<20; // cells a coordinate can go from the middle (three share a key)
        private const long NearEverywhere=long.MinValue; // for a box without an end
        private static readonly Dictionary<long,Dictionary<Batch,int>> s_near=new Dictionary<long,Dictionary<Batch,int>>();
        private static readonly Stack<Dictionary<Batch,int>> s_nearFree=new Stack<Dictionary<Batch,int>>();
        private static int s_nearVersion; // a batch came to or left a cell

        private static int NearAt(float v)=>(int)Math.Floor(Mathf.Clamp(v/NearCell,1-NearLimit,NearLimit-1));
        private static long NearKey(int x,int y,int z)=>((long)(x+NearLimit)<<42)|((long)(y+NearLimit)<<21)|(uint)(z+NearLimit);
        private static void NearCells(Vector3 min,Vector3 max,out Vector3Int lo,out Vector3Int hi)
        {
            lo=new Vector3Int(NearAt(min.x),NearAt(min.y),NearAt(min.z));
            hi=new Vector3Int(NearAt(max.x),NearAt(max.y),NearAt(max.z));
        }
        // false: no end, or as wide as a zone or more in cells: it counts as near everything
        private static bool NearFits(Bounds box,out Vector3Int lo,out Vector3Int hi)
        {
            Vector3 min=box.min,max=box.max;
            lo=hi=default;
            if(!(box.size.magnitude<=64f) || !(min.magnitude<1e6f))return false;
            NearCells(min,max,out lo,out hi);
            return true;
        }
        private static void NearCount(Batch b,Bounds box,int by)
        {
            if(!b.G.Casts)return;
            if(!NearFits(box,out Vector3Int lo,out Vector3Int hi)){NearCount(b,NearEverywhere,by);return;}
            for(int x=lo.x;x<=hi.x;x++)for(int y=lo.y;y<=hi.y;y++)for(int z=lo.z;z<=hi.z;z++)
                NearCount(b,NearKey(x,y,z),by);
        }
        private static void NearCount(Batch b,long key,int by)
        {
            if(!s_near.TryGetValue(key,out Dictionary<Batch,int> cell))
                s_near.Add(key,cell=s_nearFree.Count>0?s_nearFree.Pop():new Dictionary<Batch,int>());
            cell.TryGetValue(b,out int n);
            n+=by;
            if(n>0)
            {
                cell[b]=n;
                if(n==by)s_nearVersion++;
                return;
            }
            cell.Remove(b);
            s_nearVersion++;
            if(cell.Count==0){s_near.Remove(key);s_nearFree.Push(cell);}
        }
        // A part's box changed: a door swings mostly within the cells it was in.
        private static void NearMoved(Inst i,Bounds from)
        {
            if(NearFits(from,out Vector3Int a,out Vector3Int b) && NearFits(i.Box,out Vector3Int c,out Vector3Int d) && a==c && b==d)return;
            NearCount(i.B,from,-1);
            NearCount(i.B,i.Box,1);
        }
        private static void NearFind(Vector3Int lo,Vector3Int hi,HashSet<Batch> into)
        {
            into.Clear();
            if(s_near.TryGetValue(NearEverywhere,out Dictionary<Batch,int> all))into.UnionWith(all.Keys);
            if((double)(hi.x-lo.x+1)*(hi.y-lo.y+1)*(hi.z-lo.z+1)>s_near.Count)
            {
                foreach(var kv in s_near)
                {
                    if(kv.Key==NearEverywhere)continue;
                    int x=(int)(kv.Key>>42)-NearLimit,y=(int)((kv.Key>>21)&0x1fffff)-NearLimit,z=(int)(kv.Key&0x1fffff)-NearLimit;
                    if(x>=lo.x && x<=hi.x && y>=lo.y && y<=hi.y && z>=lo.z && z<=hi.z)
                        foreach(Batch b in kv.Value.Keys)into.Add(b);
                }
                return;
            }
            for(int x=lo.x;x<=hi.x;x++)for(int y=lo.y;y<=hi.y;y++)for(int z=lo.z;z<=hi.z;z++)
                if(s_near.TryGetValue(NearKey(x,y,z),out Dictionary<Batch,int> cell))
                    foreach(Batch b in cell.Keys)into.Add(b);
        }
        // Whether a box is clear of what a light sees through a patch of its map (its four sides).
        internal static bool Outside(Vector4[] sides,Vector3 c,Vector3 e)
        {
            float cx=c.x,cy=c.y,cz=c.z,ex=e.x,ey=e.y,ez=e.z;
            for(int i=0;i<sides.Length;i++)
            {
                float x=sides[i].x,y=sides[i].y,z=sides[i].z;
                if(x*cx+y*cy+z*cz+sides[i].w+(x<0f?-x:x)*ex+(y<0f?-y:y)*ey+(z<0f?-z:z)*ez<0f)return true;
            }
            return false;
        }
        private static int s_patchMark;
        // The batches with a part in a cell the patch looks through.
        internal static void MarkNearPatch(Vector3 c,float range,Vector4[] sides,float reach)
        {
            s_patchMark++;
            if(s_near.TryGetValue(NearEverywhere,out Dictionary<Batch,int> all))foreach(Batch b in all.Keys)b.PatchMark=s_patchMark;
            Vector3 room=Vector3.one*(range+reach),half=Vector3.one*(NearCell*.5f+reach);
            NearCells(c-room,c+room,out Vector3Int lo,out Vector3Int hi);
            for(int x=lo.x;x<=hi.x;x++)for(int y=lo.y;y<=hi.y;y++)for(int z=lo.z;z<=hi.z;z++)
                if(!Outside(sides,new Vector3(x+.5f,y+.5f,z+.5f)*NearCell,half) && s_near.TryGetValue(NearKey(x,y,z),out Dictionary<Batch,int> cell))
                    foreach(Batch b in cell.Keys)b.PatchMark=s_patchMark;
        }
        // (one that casts nothing on screen isn't in the cells)
        internal static bool NearPatch(int id)=>!s_batchList[id].G.Casts || s_batchList[id].PatchMark==s_patchMark;
        private static void NearClear(){ s_near.Clear();s_nearFree.Clear();s_nearVersion++; }
    }
}
