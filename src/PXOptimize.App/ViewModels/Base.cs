using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Core;
using PXOptimize.Domain;

namespace PXOptimize.App.ViewModels;

/// <summary>Base das páginas: carregamento sob demanda, estado de ocupado, cancelamento e tratamento centralizado de erros.</summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected AppServices S { get; }
    protected ActionExecutor Actions { get; }
    public LiveData Live { get; }
    private bool _loaded;
    private CancellationTokenSource? _cts;

    protected PageViewModel(AppServices s, ActionExecutor actions, LiveData live) { S = s; Actions = actions; Live = live; }

    public abstract string Key { get; }
    public abstract string Title { get; }
    public virtual string Subtitle => "";
    public bool IsExpert => S.Settings.Mode == UserMode.Especialista;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _status = "";

    public async Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(IsExpert));
        if (!_loaded) { _loaded = true; await Guard(LoadAsync, "Carregando…"); }
        else await OnReturnAsync();
    }

    public virtual void OnNavigatedFrom() { }
    protected virtual Task LoadAsync() => Task.CompletedTask;
    protected virtual Task OnReturnAsync() => Task.CompletedTask;

    protected CancellationToken NewToken()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    [RelayCommand]
    protected void Cancel()
    {
        _cts?.Cancel();
        Status = "Cancelando…";
    }

    protected async Task Guard(Func<Task> work, string? busyText = null)
    {
        try
        {
            IsBusy = true;
            if (busyText != null) Status = busyText;
            await work();
            if (Status == busyText) Status = "";
        }
        catch (OperationCanceledException) { Status = "Operação cancelada."; }
        catch (Exception ex)
        {
            Status = "Erro: " + ex.Message;
            S.Log.Error(Key, ex.Message, ex);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    protected async Task RunAction(string actionId)
    {
        await Guard(async () => { Status = await Actions.ExecuteAsync(actionId); }, "Executando…");
    }

    protected static ObservableCollection<T> Obs<T>(IEnumerable<T> items) => new(items);
}

/// <summary>Item selecionável genérico (filtros, módulos, categorias).</summary>
public sealed partial class Choice : ObservableObject
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    [ObservableProperty] private bool _selected;
    [ObservableProperty] private string _detail = "";
}
