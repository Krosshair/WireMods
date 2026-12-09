using System;
using System.Collections.Generic;
using UnityEngine;

namespace WiresShadows
{
    internal sealed class BatchUploadRanges
    {
        private struct Range { internal int First, Last; }
        private readonly List<Range> ranges = new List<Range>();
        private static readonly Comparison<Range> s_order = (a,b) => a.First.CompareTo(b.First);
        private bool ordered = true;

        internal void Add(int first,int last)
        {
            if(first>last)return;
            if(ranges.Count!=0 && first<ranges[ranges.Count-1].First)ordered=false;
            ranges.Add(new Range{First=first,Last=last});
        }

        internal void Send<T>(GraphicsBuffer buffer,T[] data) where T:struct
        {
            if(ranges.Count==0)return;
            if(!ordered)ranges.Sort(s_order);
            int first=ranges[0].First,last=ranges[0].Last;
            int gap=8192/buffer.stride;
            for(int i=1;i<ranges.Count;i++)
            {
                Range next=ranges[i];
                if(next.First-last-1<=gap){if(next.Last>last)last=next.Last;continue;}
                buffer.SetData(data,first,first,last-first+1);
                first=next.First;last=next.Last;
            }
            buffer.SetData(data,first,first,last-first+1);
            Clear();
        }

        internal void Clear(){ranges.Clear();ordered=true;}
    }
}
