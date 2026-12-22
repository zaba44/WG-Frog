// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Security;
using System.Security.Principal;
using System.Text;

namespace FrogVXLAN.Siec;

/// <summary>
/// Uruchamianie po zalogowaniu. Program wymaga administratora, a takich Windows nie startuje z klucza Run, wiec robi to
/// zadanie w harmonogramie: na koncie zalogowanego uzytkownika (klucze tuneli odczyta tylko ono) i bez pytania UAC.
/// </summary>
public static class StartZWindows
{
    public const string Argument = "--zasobnik";
    private const string Nazwa = "WG-Frog - start z Windows";

    public static bool Wlaczony() => SystemSieci.Uruchom("schtasks.exe", "/query", "/tn", Nazwa).Kod == 0;

    public static void Ustaw(bool wlacz)
    {
        if (!wlacz)
        {
            if (!Wlaczony()) return;
            var (k, t) = SystemSieci.Uruchom("schtasks.exe", "/delete", "/tn", Nazwa, "/f");
            if (k != 0) throw new InvalidOperationException(T("Nie udało się wyłączyć startu z Windows: ", "Could not turn off starting with Windows: ") + t);
            return;
        }
        string plik = Path.Combine(Path.GetTempPath(), $"wg-frog-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(plik, Xml(WindowsIdentity.GetCurrent().User!.Value, Environment.ProcessPath!), Encoding.Unicode);
            var (kod, tekst) = SystemSieci.Uruchom("schtasks.exe", "/create", "/tn", Nazwa, "/xml", plik, "/f");
            if (kod != 0) throw new InvalidOperationException(T("Nie udało się włączyć startu z Windows: ", "Could not turn on starting with Windows: ") + tekst);
        }
        finally { File.Delete(plik); }
    }

    /// <summary>Domyslne zadanie nie ruszyloby na baterii i skonczyloby sie po trzech dniach, stad wlasny opis.</summary>
    public static string Xml(string uzytkownik, string program) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{uzytkownik}</UserId></LogonTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{uzytkownik}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SecurityElement.Escape(program)}</Command><Arguments>{Argument}</Arguments><WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(program))}</WorkingDirectory></Exec></Actions>
        </Task>
        """;
}
