// Where on screen the water that shows can reflect from, as the passes that get the screen ready for its rays use it
// (Water.cs). _Reach holds it in pixels, x y from and x y to; it's rounded out to whole cells of the coarsest depth
// level, with one to spare for the reflection's blur.
float4 ReachRounded(uint2 low, uint2 high)
{
    return float4(max(int2(low / 64) * 64 - 64, 0), (high + 63) / 64 * 64 + 64);
}
