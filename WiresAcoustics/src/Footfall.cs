using System;

namespace WiresAcoustics
{
    // One foot's rise and fall over an animation: a step is the sole having been lifted and reaching
    // the ground again. tools/StepBake runs this over every animation, the game over the table that
    // makes (StepClock).
    internal struct Footfall
    {
        // Metres. Breathing and weight shifts stay under Lift, every walk and run cycle goes well
        // over. Within Touch of the ground the sole is down.
        private const float Lift = 0.05f, Touch = 0.01f;
        private float m_low, m_last, m_fastest;
        private bool m_up, m_seen;

        // The fastest it fell before the last step, in metres a second.
        internal float Strength => m_fastest;

        public void Reset() => m_seen = false;

        // `floor`: the lowest the animation takes this sole. A sole the animation sinks into the
        // ground meets it at zero, one it keeps above meets it there.
        public bool Landed(float height, float dt, float floor)
        {
            if (!m_seen)
            {
                m_seen = true;
                m_up = false;
                m_low = m_last = height;
                return false;
            }
            float fall = (m_last - height) / dt;
            m_last = height;
            if (!m_up)
            {
                if (height < m_low) m_low = height;
                else if (height - Math.Max(m_low, 0f) > Lift)
                {
                    m_up = true;
                    m_fastest = 0f;
                }
                return false;
            }
            if (fall <= 0f) return false;
            if (fall > m_fastest) m_fastest = fall;
            if (height > Math.Max(floor, 0f) + Touch) return false;
            m_up = false;
            m_low = height;
            return true;
        }
    }
}
