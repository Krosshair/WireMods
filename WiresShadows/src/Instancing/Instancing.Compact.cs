using System;
using UnityEngine;

namespace WiresShadows
{
    internal static partial class Instancing
    {
        private struct CompactTile { internal uint Batch, Tile, First, Count; }
        private static CompactTile[] s_compactTiles = new CompactTile[256];
        private static int s_compactCount, s_compactMultiCount;
        private static bool s_compactDirty = true;
        private static GraphicsBuffer s_compactTilesBuf, s_compactCountsBuf, s_compactTempBuf;
        private static int s_kCompactPack;
        private static readonly int CompactTilesId = Shader.PropertyToID("_WireCompactTiles"),
            CompactCountsId = Shader.PropertyToID("_WireCompactCounts"),
            CompactTempId = Shader.PropertyToID("_WireCompactTemp"),
            CompactCountId = Shader.PropertyToID("_WireCompactJobCount"),
            CompactWidthId = Shader.PropertyToID("_WireCompactJobWidth");

        private static int TileCount(int n) => Mathf.Max(1, (n + 255) / 256);

        private static void SendCompactTiles()
        {
            if(s_compactDirty)
            {
                SunInvalidate();
                s_depthDirty=true;
                s_compactDirty=false;
                int count=0;
                foreach(Batch b in s_batchList)
                    if(b!=null && !b.Key.FaceOnly)count+=TileCount(b.Members.Count);
                if(s_compactTiles.Length<count)Array.Resize(ref s_compactTiles,Mathf.NextPowerOfTwo(count));
                int at=0;
                // Multi-tile jobs form a contiguous prefix. The pack pass
                // visits only that prefix, and is omitted when it is empty.
                for(int pass=0;pass<2;pass++)
                {
                    foreach(Batch b in s_batchList)
                    {
                        if(b==null || b.Key.FaceOnly)continue;
                        int first=at,tiles=TileCount(b.Members.Count);
                        if((tiles==1)!=(pass==1))continue;
                        for(int i=0;i<tiles;i++)
                            s_compactTiles[at++]=new CompactTile{Batch=(uint)b.Id,Tile=(uint)i,First=(uint)first,Count=(uint)tiles};
                    }
                    if(pass==0)s_compactMultiCount=at;
                }
                s_compactCount=count;
                if(count>0)
                {
                    if(s_compactTilesBuf==null || s_compactTilesBuf.count<count)
                    {
                        s_compactTilesBuf?.Release();s_compactCountsBuf?.Release();
                        int cap=Mathf.NextPowerOfTwo(Mathf.Max(64,count));
                        s_compactTilesBuf=new GraphicsBuffer(GraphicsBuffer.Target.Structured,cap,16);
                        s_compactCountsBuf=new GraphicsBuffer(GraphicsBuffer.Target.Structured,cap,4);
                    }
                    s_compactTilesBuf.SetData(s_compactTiles,0,0,count);
                }
            }
            int tempSize=s_compactMultiCount==0?1:s_listBuf.count;
            if(s_compactCount!=0 && (s_compactTempBuf==null || s_compactTempBuf.count<tempSize))
            {
                s_compactTempBuf?.Release();
                s_compactTempBuf=new GraphicsBuffer(GraphicsBuffer.Target.Structured,tempSize,4);
            }
        }

        private static void CompactVisible(ComputeShader cs)
        {
            SendCompactTiles();
            if(s_compactCount==0)return;
            int width=Mathf.Min(65535,s_compactCount),height=(s_compactCount+width-1)/width;
            cs.SetInt(CompactCountId,s_compactCount);cs.SetInt(CompactWidthId,width);
            cs.SetBuffer(s_kCompact,BatchesId,s_batchBuf);
            cs.SetBuffer(s_kCompact,MembersId,s_memberBuf);
            cs.SetBuffer(s_kCompact,VisId,s_visBuf);
            cs.SetBuffer(s_kCompact,CompactTilesId,s_compactTilesBuf);
            cs.SetBuffer(s_kCompact,CompactCountsId,s_compactCountsBuf);
            cs.SetBuffer(s_kCompact,CompactTempId,s_compactTempBuf);
            cs.SetBuffer(s_kCompact,ArgsId,s_argsBuf);
            cs.SetBuffer(s_kCompact,ListRwId,s_listBuf);
            cs.Dispatch(s_kCompact,width,height,1);
            if(s_compactMultiCount==0)return;
            width=Mathf.Min(65535,s_compactMultiCount);height=(s_compactMultiCount+width-1)/width;
            cs.SetInt(CompactCountId,s_compactMultiCount);cs.SetInt(CompactWidthId,width);
            cs.SetBuffer(s_kCompactPack,BatchesId,s_batchBuf);
            cs.SetBuffer(s_kCompactPack,ArgsId,s_argsBuf);
            cs.SetBuffer(s_kCompactPack,ListRwId,s_listBuf);
            cs.SetBuffer(s_kCompactPack,CompactTilesId,s_compactTilesBuf);
            cs.SetBuffer(s_kCompactPack,CompactCountsId,s_compactCountsBuf);
            cs.SetBuffer(s_kCompactPack,CompactTempId,s_compactTempBuf);
            cs.Dispatch(s_kCompactPack,width,height,1);
        }

        private static void ClearCompactTiles()
        {
            s_compactTilesBuf?.Release();s_compactCountsBuf?.Release();s_compactTempBuf?.Release();
            s_compactTilesBuf=s_compactCountsBuf=s_compactTempBuf=null;
            s_compactCount=s_compactMultiCount=0;s_compactDirty=true;
        }
    }
}
