using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FileCaddie.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? property = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(property);
        return true;
    }

    /// <summary>With an empty name every property is refreshed.</summary>
    protected void Raise(string? property) => PropertyChanged?.Invoke(this, new(property));
}
