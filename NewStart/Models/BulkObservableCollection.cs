using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace NewStart.Models
{
    /// <summary>
    /// An <see cref="ObservableCollection{T}"/> that can swap its whole contents with one change
    /// notification. The search list was cleared and refilled an item at a time on every
    /// keystroke, and each of those was a notification the list answered with a layout pass.
    /// </summary>
    public sealed class BulkObservableCollection<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IEnumerable<T> items)
        {
            CheckReentrancy();

            Items.Clear();
            foreach (var item in items) Items.Add(item);

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
