#ifndef WIRE_SHADOW_MATH
#define WIRE_SHADOW_MATH
float WireBiasedDistance(float dist, float viewZ)
{
    float inv = 1 / viewZ;
    float len = dist / viewZ;
    float slope = 1.5 * (abs(ddx(inv)) + abs(ddy(inv)));
    float longer = 1.5 * viewZ * (abs(ddx(len)) + abs(ddy(len)));
    return min(dist / max(1 - slope * viewZ, 1e-4) + longer, 60000);
}
#endif
