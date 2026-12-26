using System.Collections.ObjectModel;
using System.IO;
using FileCaddie.App.Resources;
using FileCaddie.Core;
using FileCaddie.Core.Storage;

namespace FileCaddie.App;

public sealed class BasketViewModel(Basket basket) : ObservableObject
{
    private Basket _basket = basket;

    public long Id => _basket.Id;
    public string Name => _basket.Name;
    public int ItemCount => _basket.ItemCount;
    public string AccessibleName => string.Format(Strings.BasketItemCount, Name, ItemCount);

    public void Update(Basket basket)
    {
        _basket = basket;
        Raise("");
    }
}

/// <param name="State">Null while the item is still being checked.</param>
public sealed record ItemViewModel(BasketItem Item, ItemState? State)
{
    public string Name => Path.GetFileName(Item.Path) is { Length: > 0 } name ? name : Item.Path;
    public string Folder => Path.GetDirectoryName(Item.Path) ?? "";
    public string Size => Item.Size is { } size ? Display.Size(size) : Strings.SizeFolder;
    public bool NeedsAttention => State is ItemState.Missing or ItemState.Changed;

    public string Status => State switch
    {
        null => Strings.StateChecking,
        ItemState.Missing => Strings.StateMissing,
        ItemState.Changed => Strings.StateChanged,
        _ => Strings.StateUnchanged,
    };

    public string AccessibleName => $"{Name}, {Folder}, {Size}, {Status}";
}

public sealed class MainViewModel : ObservableObject
{
    private readonly BasketStore _store;
    private BasketViewModel? _selectedBasket;
    private IReadOnlyList<ItemViewModel> _items = [];
    private string _status = "";
    private int _loads;

    public MainViewModel(BasketStore store, BasketRunner runner)
    {
        _store = store;
        Runner = runner;
        RefreshBaskets();
        SelectedBasket = Baskets.FirstOrDefault();
    }

    public BasketRunner Runner { get; }

    public ObservableCollection<BasketViewModel> Baskets { get; } = [];

    public BasketViewModel? SelectedBasket
    {
        get => _selectedBasket;
        set
        {
            if (Set(ref _selectedBasket, value))
            {
                Status = "";
                _ = LoadItemsAsync();
            }
        }
    }

    public IReadOnlyList<ItemViewModel> Items
    {
        get => _items;
        private set
        {
            Set(ref _items, value);
            Raise(nameof(IsEmpty));
        }
    }

    public bool CanUndo { get; private set; }

    public bool IsEmpty => Items.Count == 0;

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public void CreateBasket(string name)
    {
        var basket = _store.CreateBasket(name);
        RefreshBaskets();
        SelectedBasket = Baskets.Single(b => b.Id == basket.Id);
    }

    public void RenameBasket(BasketViewModel basket, string name)
    {
        _store.RenameBasket(basket.Id, name);
        RefreshBaskets();
    }

    public void DeleteBasket(BasketViewModel basket)
    {
        var index = Baskets.IndexOf(basket);
        _store.DeleteBasket(basket.Id);
        RefreshBaskets();
        SelectedBasket = Baskets.ElementAtOrDefault(Math.Min(index, Baskets.Count - 1));
    }

    /// <summary>Adds to the given or the open basket, and creates a first basket if there is none.</summary>
    /// <returns>What happened, for the status line or a notification.</returns>
    public async Task<string> AddPathsAsync(IReadOnlyCollection<string> paths, BasketViewModel? target = null)
    {
        if (target is not null)
        {
            SelectedBasket = target;
        }
        else if (SelectedBasket is null)
        {
            CreateBasket(Strings.DefaultBasketName);
        }

        var id = SelectedBasket!.Id;
        var result = await Task.Run(() => _store.AddItems(id, paths));
        await RefreshAsync();

        var parts = new List<string> { string.Format(Strings.AddedStatus, result.Added) };
        if (result.AlreadyInBasket > 0)
        {
            parts.Add(string.Format(Strings.AlreadyInBasketStatus, result.AlreadyInBasket));
        }

        if (result.NotFound.Count > 0)
        {
            parts.Add(string.Format(Strings.NotFoundStatus, string.Join(", ", result.NotFound)));
        }

        return Status = string.Join(" ", parts);
    }

    public async Task RemoveItemsAsync(IEnumerable<ItemViewModel> items)
    {
        _store.RemoveItems(items.Select(i => i.Item.Id));
        await RefreshAsync();
    }

    public Task RefreshAsync()
    {
        RefreshBaskets();
        return LoadItemsAsync();
    }

    private void RefreshBaskets()
    {
        CanUndo = Runner.CanUndoLastMove();
        Raise(nameof(CanUndo));

        // Updates in place, so the list keeps its selection and focus.
        var current = _store.GetBaskets();
        foreach (var gone in Baskets.Where(b => current.All(c => c.Id != b.Id)).ToList())
        {
            Baskets.Remove(gone);
        }

        foreach (var basket in current)
        {
            if (Baskets.FirstOrDefault(b => b.Id == basket.Id) is { } known)
            {
                known.Update(basket);
            }
            else
            {
                Baskets.Add(new(basket));
            }
        }
    }

    private async Task LoadItemsAsync()
    {
        var load = ++_loads;
        if (SelectedBasket is not { } basket)
        {
            Items = [];
            return;
        }

        // Shows the list at once; looking at every file can take a while on a network drive.
        var known = Items.ToDictionary(i => i.Item, i => i.State);
        Items = [.. _store.GetItems(basket.Id).Select(i => new ItemViewModel(i, known.GetValueOrDefault(i)))];
        var checkedItems = await Task.Run(() => _store.CheckItems(basket.Id));
        if (load != _loads)
        {
            return; // Another basket was opened meanwhile.
        }

        Items = [.. checkedItems.Select(i => new ItemViewModel(i.Item, i.State))];
        Status = Items.Count == 0 ? "" : string.Format(
            Strings.ItemsSummary,
            Items.Count,
            Items.Count(i => i.State == ItemState.Missing),
            Items.Count(i => i.State == ItemState.Changed));
    }
}
