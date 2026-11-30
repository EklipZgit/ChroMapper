using UnityEngine;

public sealed class DisableWhenMirrorIsEnabled : MonoBehaviour
{
    public PlanarReflection Mirror;

    private void Start()
    {
        Mirror.ReflectionRenderingChanged += SetMirrorRendering;
        SetMirrorRendering(Mirror.IsRenderingReflection);
    }

    private void OnDestroy()
    {
        Mirror.ReflectionRenderingChanged -= SetMirrorRendering;
    }

    private void SetMirrorRendering(bool rendered) => gameObject.SetActive(!rendered);
}
