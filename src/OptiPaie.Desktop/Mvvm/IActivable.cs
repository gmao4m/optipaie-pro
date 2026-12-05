namespace OptiPaie.Desktop.Mvvm
{
    /// <summary>Implemented by module view models that refresh their data when shown.</summary>
    public interface IActivable
    {
        void OnActivated();
    }

    /// <summary>1.54.0: a screen that can read its data again without moving (same day, same tab).</summary>
    public interface IReloadable
    {
        void ReloadInPlace();
    }
}
