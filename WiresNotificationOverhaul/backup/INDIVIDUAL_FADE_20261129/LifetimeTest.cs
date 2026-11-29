using System;
using System.Collections.Generic;
public static class NoticeLifetimeTest {
    private sealed class Notice { internal float Age; }
    private const float FadeDuration = 1f;
    private static readonly LinkedList<Notice> ActiveNotifications = new LinkedList<Notice>();
        private static void AdvanceNotifications(float dt, float duration)
        {
            // Expire only the affected notice; merged notices reset their own age.
            LinkedListNode<Notice> node = ActiveNotifications.First;
            while (node != null)
            {
                LinkedListNode<Notice> next = node.Next;
                node.Value.Age += dt;
                if (node.Value.Age >= duration)
                    ActiveNotifications.Remove(node);
                node = next;
            }
        }

        private static float FadeProgress(float age, float duration)
        {
            float fade = Math.Min(FadeDuration, duration);
            return Math.Max(0f, Math.Min(1f, (age - (duration - fade)) / fade));
        }

    private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); }
    private static bool Eq(float a,float b) { return Math.Abs(a-b)<0.0001f; }
    public static string Run() {
        var a = new Notice(); ActiveNotifications.AddLast(a);
        AdvanceNotifications(2f,4f);
        var b = new Notice(); ActiveNotifications.AddLast(b);
        AdvanceNotifications(1.5f,4f);
        Check(Eq(FadeProgress(a.Age,4f),.5f) && Eq(FadeProgress(b.Age,4f),0f),"independent fade");
        a.Age=0f;
        Check(Eq(FadeProgress(a.Age,4f),0f) && Eq(b.Age,1.5f),"merge resets only target");
        AdvanceNotifications(2.5f,4f);
        Check(ActiveNotifications.Count==1 && ActiveNotifications.First.Value==a,"non-head expiration");
        AdvanceNotifications(1.5f,4f);
        Check(ActiveNotifications.Count==0,"last expires");
        ActiveNotifications.AddLast(new Notice()); ActiveNotifications.AddLast(new Notice());
        AdvanceNotifications(10f,4f);
        Check(ActiveNotifications.Count==0,"multiple expire in same tick");
        Check(Eq(FadeProgress(0f,.1f),0f) && Eq(FadeProgress(.05f,.1f),.5f) && Eq(FadeProgress(.1f,.1f),1f),"short duration");
        Check(Eq(FadeProgress(2f,4f),0f) && Eq(FadeProgress(4f,4f),1f),"fade endpoints");
        return "7 lifetime assertions passed";
    }
}