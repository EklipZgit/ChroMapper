using UnityEngine;

public class ParticleSystemEffect : MonoBehaviour
{
    public ColorSchemeProvider ColorSchemeProvider;
    public bool LightOnStart;
    public ParticleSystem ParticleSystem;

    private ParticleSystem.MainModule mainModule;
    private ParticleSystem.Particle[] particles;
    private Color particleColor;
    private bool initialized;
    private bool hasColor;

    internal Color? AppliedColor => hasColor ? particleColor : null;

    public void Initialize()
    {
        if (initialized)
            return;

        mainModule = ParticleSystem.main;
        particles = new ParticleSystem.Particle[mainModule.maxParticles];
        if (ParticleSystem.TryGetComponent<TimelineParticleSystem>(out var timeline))
            timeline.BindColorSource(this);

        initialized = true;
    }

    public void SetColor(Color color)
    {
        if (hasColor && color.Equals(particleColor))
            return;

        particleColor = color;
        hasColor = true;
        mainModule.startColor = color;
        var count = ParticleSystem.GetParticles(particles, particles.Length);
        ApplyParticleColor(particles, count, color);
        ParticleSystem.SetParticles(particles, count);
    }

    internal static void ApplyParticleColor(ParticleSystem.Particle[] particles, int count, Color32 color)
    {
        for (var index = 0; index < count; index++)
            particles[index].startColor = color;
    }
}
