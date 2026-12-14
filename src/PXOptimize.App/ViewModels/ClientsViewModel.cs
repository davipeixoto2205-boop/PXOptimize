using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PXOptimize.App.Services;
using PXOptimize.Core;
using PXOptimize.Domain;
using PXOptimize.Reporting;

namespace PXOptimize.App.ViewModels;

/// <summary>Cadastro de clientes e histórico de atendimentos (edição Technician). Dados pessoais ficam cifrados com DPAPI.</summary>
public sealed partial class ClientsViewModel : PageViewModel
{
    public ClientsViewModel(AppServices s, ActionExecutor a, LiveData l) : base(s, a, l) { }
    public override string Key => "clients";
    public override string Title => "Clientes e atendimentos";
    public override string Subtitle => "Para técnicos de informática — dados de clientes cifrados neste computador";

    [ObservableProperty] private ObservableCollection<ClientRecord> _clients = new();
    [ObservableProperty] private ClientRecord? _selected;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _contact = "";
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private ObservableCollection<ServiceVisit> _visits = new();
    [ObservableProperty] private ServiceVisit? _selectedVisit;
    [ObservableProperty] private string _visitSummary = "";
    public string MachineInfo => $"Este computador: {Environment.MachineName} · identificador {MachineIdentity.Id()}";

    protected override Task LoadAsync() { Refresh(); return Task.CompletedTask; }
    protected override Task OnReturnAsync() { Refresh(); return Task.CompletedTask; }

    private void Refresh()
    {
        var id = Selected?.Id;
        Clients = Obs(S.Clients.GetClients().Where(c => string.IsNullOrWhiteSpace(Search) || c.Name.Contains(Search, StringComparison.CurrentCultureIgnoreCase) || c.Contact.Contains(Search, StringComparison.CurrentCultureIgnoreCase)));
        Selected = Clients.FirstOrDefault(c => c.Id == id);
    }

    partial void OnSearchChanged(string value) => Refresh();

    partial void OnSelectedChanged(ClientRecord? value)
    {
        Name = value?.Name ?? ""; Contact = value?.Contact ?? ""; Notes = value?.Notes ?? "";
        Visits = value == null ? new() : Obs(S.Clients.GetVisits(value.Id));
    }

    [RelayCommand] private void New() { Selected = null; Name = Contact = Notes = ""; }

    [RelayCommand]
    private void Save()
    {
        if (string.IsNullOrWhiteSpace(Name)) { Status = "Informe o nome do cliente."; return; }
        var c = Selected ?? new ClientRecord();
        c.Name = Name.Trim(); c.Contact = Contact.Trim(); c.Notes = Notes.Trim();
        var id = S.Clients.SaveClient(c);
        Refresh();
        Selected = Clients.FirstOrDefault(x => x.Id == id);
        Status = "Cliente salvo (dados cifrados).";
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { } c) return;
        if (!Dialogs.Confirm("Excluir cliente", $"Excluir '{c.Name}' e os {c.VisitCount} atendimento(s) registrados? Os relatórios já gerados (arquivos) não são apagados.", RiskLevel.Critica, false)) return;
        S.Clients.DeleteClient(c.Id);
        Selected = null;
        Refresh();
        Status = "Cliente excluído.";
    }

    [RelayCommand]
    private void RegisterVisit()
    {
        if (Selected is not { } c) { Status = "Selecione um cliente."; return; }
        var scans = S.Db.GetScans(2);
        var v = new ServiceVisit
        {
            ClientId = c.Id, MachineName = Environment.MachineName, MachineId = MachineIdentity.Id(),
            Summary = string.IsNullOrWhiteSpace(VisitSummary) ? "Atendimento registrado pelo PX Optimize." : VisitSummary.Trim(),
            ScoreAfter = scans.FirstOrDefault()?.Health.Score, ScoreBefore = scans.Skip(1).FirstOrDefault()?.Health.Score,
        };
        S.Clients.AddVisit(v);
        VisitSummary = "";
        OnSelectedChanged(c);
        Refresh();
        Status = "Atendimento registrado para este computador.";
    }

    [RelayCommand]
    private Task ClientReport() => Guard(async () =>
    {
        if (Selected is not { } c) { Status = "Selecione um cliente."; return; }
        var scans = S.Db.GetScans(2);
        var folder = Path.Combine(AppPaths.Reports, "clientes");
        var data = new ReportData
        {
            Title = "Relatório de atendimento técnico", ClientName = c.Name, TechnicianName = S.Settings.TechnicianName,
            Snapshot = await S.Hardware.GetSnapshotAsync(), Scan = scans.FirstOrDefault(), PreviousScan = scans.Skip(1).FirstOrDefault(),
            Changes = S.Db.GetHistory(100).Where(h => h.Risk > RiskLevel.Leitura).ToList(), Benchmarks = S.Db.GetBenchmarks(null, 20),
            Anonymize = false, MachineId = MachineIdentity.Id(),
            LogoPath = S.Settings.ReportLogoPath,
        };
        var path = await Task.Run(() => ReportGenerator.Generate(data, "HTML", folder));
        S.Db.AddReport("HTML", path, false);
        S.Clients.AddVisit(new ServiceVisit
        {
            ClientId = c.Id, MachineName = Environment.MachineName, MachineId = MachineIdentity.Id(), Summary = "Relatório de atendimento gerado.",
            ScoreAfter = data.Scan?.Health.Score, ScoreBefore = data.PreviousScan?.Health.Score, ReportPath = path,
        });
        OnSelectedChanged(c);
        ProcessRunner.OpenShell(path);
        Status = "Relatório do cliente gerado: " + path + " (não anonimizado: contém o nome do cliente).";
    }, "Gerando relatório do cliente…");

    [RelayCommand]
    private void OpenVisitReport()
    {
        if (SelectedVisit?.ReportPath is { Length: > 0 } p && File.Exists(p)) ProcessRunner.OpenShell(p);
        else Status = "Este atendimento não tem relatório salvo.";
    }
}
