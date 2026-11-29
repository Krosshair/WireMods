using System;
public static class StackMotionTest {
    private const float FadeDuration = 1f;
    private sealed class Notice {
        internal bool HasStackPosition;
        internal float StackTarget, StackOffset, StackStart, StackElapsed, StackPivot;
    }
    private static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}        private static float StackMotion(Notice notice, float target, float pivot, float dt)
        {
            if (!notice.HasStackPosition || notice.StackPivot != pivot)
            {
                notice.HasStackPosition = true;
                notice.StackPivot = pivot;
                notice.StackTarget = target;
                notice.StackOffset = notice.StackStart = 0f;
                notice.StackElapsed = FadeDuration;
                return 0f;
            }
            if (notice.StackTarget != target)
            {
                // Repeated insertions/removals start from the current visual
                // position, not from a previous layout slot.
                notice.StackStart = notice.StackOffset += notice.StackTarget - target;
                notice.StackTarget = target;
                notice.StackElapsed = 0f;
            }
            else if (notice.StackElapsed < FadeDuration)
            {
                notice.StackElapsed = Math.Min(FadeDuration, notice.StackElapsed + dt);
                float remaining = 1f - notice.StackElapsed / FadeDuration;
                notice.StackOffset = notice.StackStart * remaining * remaining * remaining;
            }
            return notice.StackOffset;
        }

    public static void Run(){
        var n=new Notice();
        Check(StackMotion(n,100,0,0)==0,"new row starts at target");
        Check(StackMotion(n,64,0,0)==36,"reflow retains previous visual position");
        Check(StackMotion(n,64,0,.5f)==4.5f,"cubic ease out midpoint");
        Check(StackMotion(n,28,0,0)==40.5f,"interrupted reflow remains continuous");
        Check(StackMotion(n,28,0,1)==0,"reflow reaches target exactly");
        Check(StackMotion(n,64,1,0)==0,"preset change resets motion");
        Check(StackMotion(n,64,1,1)==0,"idle stack remains still");
    }
}