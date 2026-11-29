# Estado do instalador de release

O script `ThalitaSetup.iss` preserva o AppId legado `{8D6B4A1E-301F-49D2-9B61-7C3042C5E931}` e usa `ProjectThalita` como identificador de dados. Novas instalações apontam para `{autopf}\My Tali`; upgrades mantêm o destino que o Inno Setup registra para a instalação existente.

O script recusa ARM64 com uma mensagem dedicada, bloqueia downgrade quando consegue ler e comparar a versão do produto registrada no Windows e falha fechado quando a versão instalada ou candidata não pode ser interpretada. O desinstalador mantém `%ProgramData%\ProjectThalita` por padrão e, em modo interativo, só tenta removê-lo depois de um “Sim” explícito. O botão padrão da confirmação é “Não”. Desinstalação silenciosa preserva os dados. O diretório de dados por usuário em `%LocalAppData%\ProjectThalita` também é preservado; um administrador pode estar removendo o app para outro usuário.

`installer/build-desktop.ps1 -PackageRelease` agora consome o formato `schemaVersion=1` de `RELEASE_GATES.json`, verifica que cada gate aprovado possui caminho relativo seguro para um arquivo de evidência existente dentro do repositório e exige os gates técnicos e manuais de release. Com os gates manuais atuais falsos, a geração comercial permanece bloqueada.

## Não validado

- O compilador Inno Setup (`ISCC.exe`) não estava instalado/disponível no ambiente desta execução; o `.iss` não foi compilado.
- Instalação limpa, upgrade, downgrade, UAC, `/VERYSILENT`, remoção de dados e desinstalação não foram executados em VM.
- Não foi fornecido texto EULA aprovado. O instalador ainda não apresenta uma página de licença; termos existentes no app não foram convertidos em contrato legal.
- Assinatura Authenticode depende de certificado e thumbprint do titular, ainda não fornecidos.
- Não remover `%LocalAppData%\ProjectThalita` automaticamente. Para fazê-lo com segurança, o desinstalador precisa atuar sob a identidade de cada usuário que instalou/usou o My Tali.

Antes de distribuir, compilar o candidato em Windows com Inno Setup 6.3+ ou 7, testar a matriz em `MATRIZ_VALIDACAO_RELEASE.md` e anexar os logs. O suporte a ARM64 permanece negado.
