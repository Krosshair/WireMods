// The "Inverse square falloff" setting: how a light fades over its reach, mixed with Valheim's
// by as much as the setting says.
#ifndef WIRE_FALLOFF_INCLUDED
#define WIRE_FALLOFF_INCLUDED

float _WireInverseSquare; // 0 Valheim's fade, 1 all inverse square

// at: distance over range, squared. invRange2: 1 / range squared.
// Unreal's windowed inverse square (Karis 2013): (1 - x^4)^2 / (d^2 + 1), d in metres. Valheim's
// is 1 / (1 + 25 x^2), which is inverse square too but from a glow a fifth of the range wide; here
// it's 1 m wide, never wider than Valheim's. Scaled to be as bright as Valheim's half way out
// (1 / 7.25), so a room stays about as lit: hotter near the flame, a little darker at the edge.
float WireInverseSquare(float at, float invRange2)
{
    float range2 = 1 / invRange2;
    float glow = min(1, range2 / 25);
    float window = saturate(1 - at * at);
    return (1 / 7.25) / (0.9375 * 0.9375) * window * window * (0.25 * range2 + glow) / (at * range2 + glow);
}
#endif
