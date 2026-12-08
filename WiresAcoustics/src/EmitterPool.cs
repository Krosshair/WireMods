using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace WiresAcoustics
{
    // One networked sound object per event, one native graph per concurrent playback.
    // The original prefabs are never modified by this system.
    internal static class EmitterPool
    {
        private static readonly Dictionary<GameObject, GameObject> ByPrefab = new Dictionary<GameObject, GameObject>();
        private static readonly List<Pool> Pools = new List<Pool>();
        private static GameObject s_templates;
        private static int s_firstOpenPool;
        private static readonly AudioSourceCurveType[] ConstantCurves =
            { AudioSourceCurveType.SpatialBlend, AudioSourceCurveType.Spread, AudioSourceCurveType.ReverbZoneMix };
        private static int s_spawnSites, s_destroySites;
        private static bool s_awakeSite, s_localDestroySite, s_stepSpawnSite, s_stepDestroySite;
        private static readonly AccessTools.FieldRef<ZSFX, float> Delay =
            AccessTools.FieldRefAccess<ZSFX, float>("m_delay");
        private static readonly AccessTools.FieldRef<ZSFX, float> Elapsed =
            AccessTools.FieldRefAccess<ZSFX, float>("m_time");

        internal sealed class Pool
        {
            internal GameObject Template;
            internal AudioSource Authored;
            internal readonly List<PooledSoundRelay> Idle = new List<PooledSoundRelay>();
            internal bool Closed;

            // Prepare one dormant graph for an eligible death effect during
            // scene registration. Never start a clip or a procedural voice.
            internal void WarmSilent()
            {
                if (Closed || Idle.Count != 0 || Authored == null ||
                    Authored.playOnAwake || Authored.clip != null || Authored.resource != null ||
                    Authored.loop) return;
                var graph = Object.Instantiate(Template, (Transform)null, false);
                var relay = graph.GetComponent<PooledSoundRelay>();
                relay.Source = graph.GetComponent<AudioSource>();
                if (relay.Source == null || !relay.Source.isActiveAndEnabled ||
                    relay.Source.isPlaying || relay.Source.clip != null || relay.Source.resource != null)
                {
                    Object.Destroy(graph);
                    return;
                }
                relay.ReturnedFrame = -1;
                Idle.Add(relay);
            }

            internal AudioSource Acquire(PooledSoundOwner owner)
            {
                PooledSoundRelay relay = null;
                // Do not hand a graph to a new incarnation during old-owner destruction callbacks.
                for (int i = Idle.Count - 1; i >= 0; i--)
                {
                    var r = Idle[i];
                    if (r != null && r.ReturnedFrame == Time.frameCount) continue;
                    Idle.RemoveAt(i);
                    if (r == null) continue;
                    if (r.Source == null || !r.Source.isActiveAndEnabled || r.Source.isPlaying)
                    {
                        Object.Destroy(r.gameObject);
                        continue;
                    }
                    relay = r;
                    break;
                }
                bool fresh = relay == null;
                if (fresh)
                {
                    var graph = Object.Instantiate(Template, owner.transform, false);
                    relay = graph.GetComponent<PooledSoundRelay>();
                    relay.Source = graph.GetComponent<AudioSource>();
                }
                else
                {
                    relay.transform.SetParent(owner.transform, false);
                    Restore(relay.Source, Authored);
                }
                relay.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
                relay.transform.localScale = Vector3.one;
                relay.gameObject.name = owner.gameObject.name;
                relay.Armed = false;
                owner.Relay = relay;
                relay.Owner = owner;
                // Unity starts a procedural voice for Play On Awake with a
                // custom filter even when its clip is null. A reused graph
                // must enter the same state before ZSFX's first Play call.
                if (Authored.playOnAwake && Authored.resource == null)
                {
                    if (!fresh && !relay.Source.isPlaying) relay.Source.Play();
                    relay.Armed = relay.Source.isPlaying;
                }
                return relay.Source;
            }

            internal void Return(PooledSoundRelay relay)
            {
                relay.ResetOwner();
                if (Closed || relay.Source == null || relay.Source.isPlaying || AudioListener.pause)
                {
                    Object.Destroy(relay.gameObject);
                    return;
                }
                relay.ReturnedFrame = Time.frameCount;
                Idle.Add(relay);
            }
        }

        // All scalar changes made by ZSFX and Acoustics are reset to the authored state.
        // Clone the original AudioSource rather than constructing its mixer/curve configuration.
        private static void Restore(AudioSource s, AudioSource a)
        {
            if (s.clip != a.clip) s.clip = a.clip;
            if (s.pitch != a.pitch) s.pitch = a.pitch;
            if (s.volume != a.volume) s.volume = a.volume;
            if (s.panStereo != a.panStereo) s.panStereo = a.panStereo;
            if (s.minDistance > a.maxDistance) s.minDistance = a.minDistance;
            if (s.maxDistance < a.minDistance) s.maxDistance = a.maxDistance;
            if (s.minDistance != a.minDistance) s.minDistance = a.minDistance;
            if (s.maxDistance != a.maxDistance) s.maxDistance = a.maxDistance;
            if (s.dopplerLevel != a.dopplerLevel) s.dopplerLevel = a.dopplerLevel;
            if (s.bypassReverbZones != a.bypassReverbZones) s.bypassReverbZones = a.bypassReverbZones;
            if (s.bypassEffects != a.bypassEffects) s.bypassEffects = a.bypassEffects;
            if (s.bypassListenerEffects != a.bypassListenerEffects) s.bypassListenerEffects = a.bypassListenerEffects;
            if (s.reverbZoneMix != a.reverbZoneMix) s.reverbZoneMix = a.reverbZoneMix;
            if (s.spatialBlend != a.spatialBlend) s.spatialBlend = a.spatialBlend;
            if (s.spread != a.spread) s.spread = a.spread;
            if (s.priority != a.priority) s.priority = a.priority;
            if (s.outputAudioMixerGroup != a.outputAudioMixerGroup) s.outputAudioMixerGroup = a.outputAudioMixerGroup;
            if (s.mute != a.mute) s.mute = a.mute;
            if (s.loop != a.loop) s.loop = a.loop;
            if (s.ignoreListenerPause != a.ignoreListenerPause) s.ignoreListenerPause = a.ignoreListenerPause;
            if (s.ignoreListenerVolume != a.ignoreListenerVolume) s.ignoreListenerVolume = a.ignoreListenerVolume;
            if (s.spatialize != a.spatialize) s.spatialize = a.spatialize;
            if (s.spatializePostEffects != a.spatializePostEffects) s.spatializePostEffects = a.spatializePostEffects;
            if (s.velocityUpdateMode != a.velocityUpdateMode) s.velocityUpdateMode = a.velocityUpdateMode;
            if (s.rolloffMode != a.rolloffMode)
            {
                if (a.rolloffMode == AudioRolloffMode.Custom)
                    s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, a.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
                s.rolloffMode = a.rolloffMode;
            }
        }

        internal static AudioSource SourceFor(Component owner) => SourceFor(owner.gameObject);

        internal static AudioSource SourceFor(GameObject owner)
        {
            if (owner.TryGetComponent<AudioSource>(out var source)) return source;
            return owner.TryGetComponent<PooledSoundOwner>(out var logical) ? logical.Acquire() : null;
        }

        internal static AcousticFilter FilterFor(AudioSource source)
        {
            if (source.TryGetComponent<AcousticFilter>(out var filter)) return filter;
            if (source.TryGetComponent<PooledSoundRelay>(out var relay) && relay.Owner != null)
                return relay.Owner.GetComponent<AcousticFilter>();
            return null;
        }

        internal static void Bind(AcousticFilter f)
        {
            if (f.Source != null && f.Source.TryGetComponent<PooledSoundRelay>(out var relay))
                relay.Current = f;
        }

        internal static AudioSource Acquire(PooledSoundOwner owner)
        {
            return Pools[owner.PoolId].Acquire(owner);
        }

        internal static void Retire(PooledSoundOwner owner)
        {
            var relay = owner.Relay;
            if (relay == null) return;
            if (owner.Detached && owner.PoolId >= 0 && owner.PoolId < Pools.Count)
                Pools[owner.PoolId].Return(relay);
            else
            {
                relay.ResetOwner();
                if (owner.Detached) Object.Destroy(relay.gameObject);
            }
        }

        private static void Detach(PooledSoundOwner owner)
        {
            if (owner == null || owner.Detached) return;
            var relay = owner.Relay;
            var z = owner.GetComponent<ZSFX>();
            if (relay == null || relay.Source == null || z == null || relay.Source.loop ||
                !relay.Source.isActiveAndEnabled || relay.Source.isPlaying ||
                AudioListener.pause || Starts.HasPending(z)) return;
            // Delayed ZSFX instances can expire before their first Play.
            // Retain a graph only if it cannot start in the rest of this frame.
            if (Delay(z) >= 0f && (relay.Armed || !(Delay(z) > Elapsed(z) + Time.deltaTime))) return;
            relay.transform.SetParent(null, true);
            owner.Detached = true;
        }

        private static void DestroyRoot(Object obj)
        {
            if (ByPrefab.Count != 0 && obj is GameObject go)
            {
                if (go.TryGetComponent<PooledSoundRoot>(out var root))
                    foreach (var owner in root.Owners) Detach(owner);
                else if (go.TryGetComponent<PooledSoundOwner>(out var owner)) Detach(owner);
            }
            Object.Destroy(obj);
        }

        internal static GameObject Spawn(GameObject prefab, Vector3 pos, Quaternion rot)
        {
            if (Plugin.Enabled.Value && Ready && prefab != null && ByPrefab.TryGetValue(prefab, out var shell))
                return Object.Instantiate(shell, pos, rot);
            return Object.Instantiate(prefab, pos, rot);
        }

        private static GameObject SpawnStep(GameObject prefab, Vector3 pos, Quaternion rot)
        {
            return s_stepSpawnSite && s_stepDestroySite ? Spawn(prefab, pos, rot) :
                Object.Instantiate(prefab, pos, rot);
        }

        private static bool Ready => s_awakeSite && s_spawnSites == 3 && s_destroySites == 7 && Starts.PlaySiteReady;

        internal static void Play(AudioSource source)
        {
            if (source.TryGetComponent<PooledSoundRelay>(out var relay)) relay.Armed = true;
            FilterFor(source)?.RefreshHdr();
            NativeAudio.NoteStart(source,0f,10);
            long probe = NativeAudio.TraceClock();
            source.Play();
            NativeAudio.NotePlayDuration(source,probe,13);
        }

        internal static void PlayDelayed(AudioSource source, float delay)
        {
            if (source.TryGetComponent<PooledSoundRelay>(out var relay)) relay.Armed = true;
            FilterFor(source)?.RefreshHdr();
            NativeAudio.NoteStart(source,delay,11);
            long probe = NativeAudio.TraceClock();
            // Unity stores PlayDelayed as a negative relative time and adds it
            // to the FMOD clock in a later ProcessScheduledSources call.
            // PlayScheduled stores the absolute deadline instead. Preserve the
            // intended propagation delay, including when queue processing is late.
            AudioClip clip = source.clip;
            if (Plugin.Enabled.Value && !AudioListener.pause &&
                !source.loop && clip != null && clip.loadState == AudioDataLoadState.Loaded &&
                clip.loadType != AudioClipLoadType.Streaming)
            {
                double clock = AudioSettings.dspTime;
                if (clock > 0.0 && !double.IsInfinity(clock))
                {
                    NativeAudio.NoteStart(source, delay, 16);
                    source.PlayScheduled(clock + delay);
                }
                else source.PlayDelayed(delay);
            }
            else source.PlayDelayed(delay);
            NativeAudio.NotePlayDuration(source,probe,14);
        }

        internal static void Register(ZNetScene scene)
        {
            if (s_templates != null || !Ready || !Plugin.Enabled.Value || scene == null) return;
            s_templates = new GameObject("Wire audio graph templates");
            s_templates.SetActive(false);

            // Include timed local effects (bird calls, footsteps) as well as networked effects.
            // Death-only dormant graphs can be prepared after eligibility is established.
            var candidates = new HashSet<GameObject>(scene.m_prefabs);
            if (s_localDestroySite)
                foreach (var life in Resources.FindObjectsOfTypeAll<TimedDestruction>())
                    if (life != null && !life.gameObject.scene.IsValid()) candidates.Add(life.gameObject);

            foreach (var prefab in candidates)
            {
                if (prefab == null || ByPrefab.ContainsKey(prefab) || !Eligible(prefab, out var sources)) continue;
                CreatePool(prefab, sources);
            }
            WarmDeathGraphs(scene);
        }

        // Death effects are known from the actual Character prefabs, not
        // inferred from names. Only shells already approved by Eligible()
        // are considered; no whole creature or visual effect is spawned.
        private static void WarmDeathGraphs(ZNetScene scene)
        {
            var warmed = new HashSet<GameObject>();
            foreach (var prefab in scene.m_prefabs)
            {
                if (prefab == null || !prefab.TryGetComponent<Character>(out var ch) ||
                    ch.m_deathEffects?.m_effectPrefabs == null) continue;
                foreach (var effect in ch.m_deathEffects.m_effectPrefabs)
                {
                    if (effect == null || !effect.m_enabled || effect.m_prefab == null ||
                        !ByPrefab.TryGetValue(effect.m_prefab, out var shell) ||
                        !warmed.Add(shell)) continue;
                    foreach (var owner in shell.GetComponentsInChildren<PooledSoundOwner>(true))
                        Pools[owner.PoolId].WarmSilent();
                }
            }
        }

        private static bool Eligible(GameObject prefab, out AudioSource[] sources)
        {
            sources = null;
            if (!prefab.activeSelf || !prefab.TryGetComponent<TimedDestruction>(out var life) ||
                !life.enabled || !life.m_triggerOnAwake) return false;
            if (prefab.TryGetComponent<ZNetView>(out var net))
            {
                if (!net.enabled) return false;
            }
            else if (!s_localDestroySite) return false;

            sources = prefab.GetComponentsInChildren<AudioSource>(true);
            if (sources.Length == 0) return false;
            // ZSFX's vibration setup is platform-specific. Keep the original
            // flag and ZSFX calls, and do not extend eligibility on consoles.
            bool desktopVibration = Application.platform == RuntimePlatform.WindowsPlayer ||
                                    Application.platform == RuntimePlatform.WindowsEditor;
            foreach (var a in sources)
            {
                if (!a.gameObject.activeSelf || !a.TryGetComponent<ZSFX>(out var z) ||
                    a.GetComponents<AudioSource>().Length != 1 || a.GetComponents<ZSFX>().Length != 1 ||
                    !z.enabled || !z.m_playOnAwake || (z.m_useVibration && !desktopVibration) || z.m_playThroughController ||
                    z.m_fadeOutOnAwake || z.m_audioClips == null || z.m_audioClips.Length == 0 ||
                    !a.enabled || a.loop || a.spatialBlend < .5f) return false;
                // With no resource, native Play On Awake cannot start a clip.
                // ZSFX still assigns its randomly selected clip and starts it normally.
                if (a.playOnAwake && (a.clip != null || a.resource != null)) return false;
                if (a.resource != null && a.clip == null) return false;
                for (Transform t = a.transform; t != prefab.transform; t = t.parent)
                    if (!t.gameObject.activeSelf) return false;
                foreach (var type in ConstantCurves)
                {
                    var curve = a.GetCustomCurve(type);
                    if (curve != null && curve.length > 1) return false;
                }
            }

            // Independent visual components stay on the original logical hierarchy.
            foreach (var c in prefab.GetComponentsInChildren<Component>(true))
            {
                if (c is Transform || c is ParticleSystemRenderer || c is Light ||
                    c is AudioSource || c is AcousticFilter || c is ZSFX) continue;
                if (c is ParticleSystem particles)
                {
                    var action = particles.main.stopAction;
                    if ((action == ParticleSystemStopAction.Destroy || action == ParticleSystemStopAction.Disable) &&
                        ContainsSource(particles.transform, sources)) return false;
                    continue;
                }
                if (c is CamShaker && c.GetType() == typeof(CamShaker)) continue;
                // LightFlicker can destroy its node when its TTL expires. Only
                // permit a separate visual branch with no pooled source below it.
                if (c is LightFlicker && c.GetType() == typeof(LightFlicker) &&
                    !ContainsSource(c.transform, sources)) continue;
                // Disabled authored reverb filters stay with the native audio graph.
                if (c is AudioReverbFilter reverb && !reverb.enabled && reverb.GetComponent<AudioSource>() != null) continue;
                if (c != null && c.gameObject == prefab && (c is ZNetView || c is TimedDestruction)) continue;
                return false;
            }
            return true;
        }

        private static bool ContainsSource(Transform parent, AudioSource[] sources)
        {
            foreach (var source in sources)
                if (source.transform == parent || source.transform.IsChildOf(parent)) return true;
            return false;
        }

        private static void CreatePool(GameObject prefab, AudioSource[] sources)
        {
            GameObject shell = Object.Instantiate(prefab, s_templates.transform, false);
            shell.name = prefab.name;
            var cloned = shell.GetComponentsInChildren<AudioSource>(true);
            var owners = new PooledSoundOwner[cloned.Length];

            var nodes = new GameObject[cloned.Length];
            for (int i = 0; i < cloned.Length; i++)
            {
                var node = nodes[i] = cloned[i].gameObject;
                foreach (var reverb in node.GetComponents<AudioReverbFilter>())
                    Object.DestroyImmediate(reverb);
                Object.DestroyImmediate(cloned[i]);
                if (node.GetComponent<AudioSource>() != null)
                {
                    Object.DestroyImmediate(shell);
                    return;
                }
            }

            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                int id = Pools.Count;
                if (node.GetComponent<AcousticFilter>() == null) node.AddComponent<AcousticFilter>();
                var owner = node.AddComponent<PooledSoundOwner>();
                owner.PoolId = id;
                owners[i] = owner;

                // Preserve serialized native AudioSource settings by cloning its own node.
                var template = Object.Instantiate(sources[i].gameObject, s_templates.transform, false);
                while (template.transform.childCount != 0)
                    Object.DestroyImmediate(template.transform.GetChild(0).gameObject);
                foreach (var c in template.GetComponents<Component>())
                    if (!(c is Transform) && !(c is AudioSource) && !(c is AudioReverbFilter)) Object.DestroyImmediate(c);
                var audio = template.GetComponent<AudioSource>();
                template.AddComponent<PooledSoundRelay>();
                var z = sources[i].GetComponent<ZSFX>();
                // On this path ZSFX.Start assigns a real clip before Play.
                // Unity stops the null-resource procedural voice at that
                // assignment; it never contributes a nonzero sample.
                if (audio.playOnAwake && audio.resource == null &&
                    z.m_minDelay == 0f && z.m_maxDelay == 0f && z.m_maxConcurrentSources <= 0)
                    audio.playOnAwake = false;
                Pools.Add(new Pool { Template = template, Authored = audio });
            }

            if (owners.Length != 1 || owners[0].gameObject != shell)
                shell.AddComponent<PooledSoundRoot>().Owners = owners;
            ByPrefab.Add(prefab, shell);
        }

        internal static void Clear()
        {
            for (int i = s_firstOpenPool; i < Pools.Count; i++)
            {
                var pool = Pools[i];
                pool.Closed = true;
                foreach (var relay in pool.Idle)
                    if (relay != null) Object.Destroy(relay.gameObject);
                pool.Idle.Clear();
            }
            s_firstOpenPool = Pools.Count;
            if (s_templates != null) Object.Destroy(s_templates);
            s_templates = null;
            ByPrefab.Clear();
            // Ids are never recycled while an owner from the previous world can still be destroyed.
        }

        [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Awake))]
        private static class SourceBinding
        {
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> input)
            {
                var code = new List<CodeInstruction>(input);
                var found = code.FindAll(i => i.operand is MethodInfo m && m.Name == "GetComponent" &&
                    m.IsGenericMethod && m.GetGenericArguments()[0] == typeof(AudioSource));
                s_awakeSite = found.Count == 1;
                if (s_awakeSite)
                {
                    found[0].opcode = OpCodes.Call;
                    found[0].operand = AccessTools.Method(typeof(EmitterPool), nameof(SourceFor), new[] { typeof(Component) });
                }
                return code;
            }
        }

        [HarmonyPatch]
        private static class SpawnSites
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(EffectList), nameof(EffectList.Create));
                yield return AccessTools.Method(typeof(ZNetScene), "CreateObject", new[] { typeof(ZDO) });
            }
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> input, MethodBase __originalMethod)
            {
                var code = new List<CodeInstruction>(input);
                int bit = __originalMethod.DeclaringType == typeof(EffectList) ? 1 : 2;
                var found = code.FindAll(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Object) &&
                    m.Name == nameof(Object.Instantiate) && m.ReturnType == typeof(GameObject) &&
                    m.GetParameters().Length == 3 && m.GetParameters()[1].ParameterType == typeof(Vector3) &&
                    m.GetParameters()[2].ParameterType == typeof(Quaternion));
                s_spawnSites &= ~bit;
                if (found.Count == 1)
                {
                    found[0].opcode = OpCodes.Call;
                    found[0].operand = AccessTools.Method(typeof(EmitterPool), nameof(Spawn));
                    s_spawnSites |= bit;
                }
                return code;
            }
        }

        [HarmonyPatch]
        private static class DestroySites
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ZNetScene), nameof(ZNetScene.Destroy), new[] { typeof(GameObject) });
                yield return AccessTools.Method(typeof(ZNetScene), "OnZDODestroyed");
                yield return AccessTools.Method(typeof(ZNetScene), "RemoveObjects");
            }
            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> input, MethodBase __originalMethod)
            {
                var code = new List<CodeInstruction>(input);
                int bit = __originalMethod.Name == "Destroy" ? 1 : __originalMethod.Name == "OnZDODestroyed" ? 2 : 4;
                var destroy = AccessTools.Method(typeof(Object), nameof(Object.Destroy), new[] { typeof(Object) });
                var found = code.FindAll(i => i.Calls(destroy));
                s_destroySites &= ~bit;
                if (found.Count == 1)
                {
                    found[0].opcode = OpCodes.Call;
                    found[0].operand = AccessTools.Method(typeof(EmitterPool), nameof(DestroyRoot));
                    s_destroySites |= bit;
                }
                return code;
            }
        }

        [HarmonyPatch]
        private static class LocalSites
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                var timed = AccessTools.Method(typeof(TimedDestruction), "DestroyNow");
                if (timed != null) yield return timed;
                var step = AccessTools.TypeByName("FootStep");
                if (step != null)
                {
                    var spawn = AccessTools.Method(step, "DoEffect");
                    var purge = AccessTools.Method(step, "PurgeOldEffects");
                    if (spawn != null) yield return spawn;
                    if (purge != null) yield return purge;
                }
            }

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> input, MethodBase __originalMethod)
            {
                var code = new List<CodeInstruction>(input);
                bool spawn = __originalMethod.Name == "DoEffect";
                var destroy = AccessTools.Method(typeof(Object), nameof(Object.Destroy), new[] { typeof(Object) });
                var found = code.FindAll(i => spawn ?
                    i.operand is MethodInfo m && m.DeclaringType == typeof(Object) &&
                    m.Name == nameof(Object.Instantiate) && m.ReturnType == typeof(GameObject) &&
                    m.GetParameters().Length == 3 && m.GetParameters()[1].ParameterType == typeof(Vector3) &&
                    m.GetParameters()[2].ParameterType == typeof(Quaternion) : i.Calls(destroy));
                bool valid = found.Count == 1;
                if (spawn) s_stepSpawnSite = valid;
                else if (__originalMethod.DeclaringType == typeof(TimedDestruction)) s_localDestroySite = valid;
                else s_stepDestroySite = valid;
                if (valid)
                {
                    found[0].opcode = OpCodes.Call;
                    found[0].operand = AccessTools.Method(typeof(EmitterPool), spawn ? nameof(SpawnStep) : nameof(DestroyRoot));
                }
                return code;
            }
        }

        [HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static class SceneEnd
        {
            private static void Postfix() => Clear();
        }
    }

    internal sealed class PooledSoundRoot : MonoBehaviour
    {
        [SerializeField] internal PooledSoundOwner[] Owners;
    }

    internal sealed class PooledSoundOwner : MonoBehaviour
    {
        [SerializeField] internal int PoolId;
        internal PooledSoundRelay Relay;
        internal bool Detached;

        internal AudioSource Acquire()
        {
            return Relay != null ? Relay.Source : EmitterPool.Acquire(this);
        }

        private void OnDestroy() => EmitterPool.Retire(this);
    }

    internal sealed class PooledSoundRelay : MonoBehaviour
    {
        internal AudioSource Source;
        internal PooledSoundOwner Owner;
        internal int ReturnedFrame;
        private volatile AcousticFilter m_current;
        private volatile bool m_armed;
        internal AcousticFilter Current
        {
            get => m_current;
            set
            {
                AcousticFilter old = m_current;
                if (ReferenceEquals(old, value)) return;
                m_current = value;
                if (!ReferenceEquals(old, null)) old.NativeDetach();
            }
        }
        internal bool Armed
        {
            get => m_armed;
            set
            {
                if (m_armed == value) return;
                m_armed = value;
                AcousticFilter filter = m_current;
                if (!ReferenceEquals(filter, null)) filter.NativeChanged();
            }
        }
        internal void ResetOwner() { Armed = false; Current = null; Owner = null; }
        private void OnDestroy() { Armed = false; Current = null; }

        private void OnAudioFilterRead(float[] data, int channels)
        {
            if (!Armed) return;
            AcousticFilter filter = Current;
            if (!ReferenceEquals(filter, null)) filter.ReadRelay(data, channels);
        }
    }
}