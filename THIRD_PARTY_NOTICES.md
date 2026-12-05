# Avisos de componentes de terceiros

## Escopo desta revisão

Esta lista foi comparada aos arquivos `MyTali.deps.json` e `Thalita.Broker.deps.json` da publicação autocontida `win-x64` produzida em 22/11/2026. Pacotes usados somente pelos testes não fazem parte do payload de produção e foram retirados desta lista. O manifesto de dependências, os avisos upstream e os arquivos de licença continuam sendo a fonte de conferência de cada distribuição.

## Interface e telemetria — MyTali

| Componente | Versão observada | Licença declarada |
|---|---:|---|
| LibreHardwareMonitorLib | 0.9.7-pre785 | MPL-2.0 |
| DiskInfoToolkit | 2.2.2 | MPL-2.0 |
| BlackSharp.Core | 1.2.5 | MPL-2.0 |
| RAMSPDToolkit-NDD | 1.6.4 | MPL-2.0 |
| HidSharp | 2.6.4 | Apache-2.0; o `.nuspec` aponta para `LICENSE.txt` |
| Vortice.D3DCompiler, Vortice.Direct3D11, Vortice.Direct3D9, Vortice.DirectX, Vortice.DXGI, Vortice.Mathematics, Vortice.Wpf | 3.8.3 (Mathematics 2.1.0) | MIT |
| SharpGen.Runtime, SharpGen.Runtime.COM | 2.4.2-beta | MIT |
| System.CodeDom, System.IO.Ports, System.Management, System.Threading.AccessControl | 11.0.0 | MIT |
| System.ServiceProcess.ServiceController | 10.0.15 | MIT |

## Broker

O `Thalita.Broker.deps.json` da publicação examinada contém `System.CodeDom` 11.0.0, `System.Diagnostics.EventLog` 10.0.15, `System.Management` 11.0.0, `System.Security.Cryptography.ProtectedData` 10.0.15 e `System.ServiceProcess.ServiceController` 10.0.15. Os pacotes Microsoft declaram MIT nos metadados locais `.nuspec`. O teste de arquitetura não encontrou LibreHardwareMonitor, HidSharp, DiskInfoToolkit ou RAMSPDToolkit no grafo do Broker.

## Avisos upstream mantidos

- LibreHardwareMonitorLib e seus avisos de dependências: `licenses/MPL-2.0.txt` e `licenses/LibreHardwareMonitor-THIRD-PARTY-NOTICES.txt`. O aviso upstream identifica PawnIO.Modules e sua licença LGPL-2.1; nenhum driver `WinRing0` ou instalador do PawnIO é incluído ou instalado pelo My Tali.
- Vortice.Windows: aviso MIT integral em `licenses/Vortice.Windows-MIT.txt`.
- HidSharp: o metadado do pacote aponta para `LICENSE.txt` sob Apache-2.0. A distribuição de fonte deve carregar o aviso correspondente ao arquivo efetivamente distribuído; confirmar a cópia no pacote de release final antes da publicação.
- `Mono.Posix.NETStandard` 1.0.0 é carregado pelo LibreHardwareMonitor no Windows. A UI conserva a DLL gerenciada e a poda remove os auxiliares nativos. O metadado do pacote indica © Microsoft Corporation e aponta para os [termos upstream do Mono](https://go.microsoft.com/fwlink/?linkid=869050), preservados em [licenses/Mono-THIRD-PARTY-NOTICES.txt](licenses/Mono-THIRD-PARTY-NOTICES.txt). Confira os avisos com o payload final.

## Componentes que não são distribuídos

`xunit.v3.*`, Microsoft Testing Platform, Application Insights de ferramentas de teste, PresentMon, GPU-Z, Reduce Memory, SDK do .NET, ferramentas de build e executáveis de terceiros não são incluídos neste payload. PresentMon continua sendo selecionado pelo usuário no modo atual; sua origem, assinatura e licença não são validadas pelo My Tali. O runtime .NET autocontido e o Windows permanecem sujeitos aos termos aplicáveis da Microsoft.

As versões e expressões de licença acima foram lidas dos metadados `.nuspec` presentes no cache local e confrontadas com os `.deps.json` publicados. Isso não substitui a revisão jurídica da distribuição final nem a conferência de avisos de cada binário.
