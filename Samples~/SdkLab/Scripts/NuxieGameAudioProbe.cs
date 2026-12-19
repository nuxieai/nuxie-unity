#if DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using UnityEngine;

namespace Nuxie.Unity.Samples
{
    // Explicit development-only probe for audio playback alongside native Experiences.
    public sealed class NuxieGameAudioProbe : MonoBehaviour
    {
        private INuxieClient sdk;
        private AudioSource tone;
        private AudioClip clip;
        private readonly float[] output = new float[256];
        private bool baseline;

        public void Initialize(INuxieClient client)
        {
            sdk = client;
            if (FindAnyObjectByType<AudioListener>() == null) gameObject.AddComponent<AudioListener>();
            tone = gameObject.AddComponent<AudioSource>();
            clip = AudioClip.Create("Qualification 440Hz", 48000 * 30, 1, 48000, false);
            var samples = new float[clip.samples];
            for (var i = 0; i < samples.Length; i++) samples[i] = .1f * Mathf.Sin(i * 2 * Mathf.PI * 440 / 48000);
            clip.SetData(samples, 0);
            tone.clip = clip; tone.loop = true; tone.Play();
        }

        private void Update()
        {
            if (tone == null || baseline) return;
            if (tone.timeSamples > 9600 && Peak() > .001f)
            {
                baseline = true;
                Debug.Log("NUXIE_GAME_AUDIO baseline samples=" + tone.timeSamples + " peak=" + Peak());
            }
        }

        private float Peak() { tone.GetOutputData(output, 0); float peak = 0; foreach (var value in output) peak = Mathf.Max(peak, Mathf.Abs(value)); return peak; }
        private void OnDestroy() { if (clip != null) Destroy(clip); }
    }
}
#endif
