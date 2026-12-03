# Compilar no Windows

Use Windows 11 x64 e o SDK .NET 10 indicado em global.json. As dependências são restauradas do NuGet; o SDK e as ferramentas não fazem parte desta fonte.

```powershell
dotnet restore dotnet/ProjectThalita.sln -p:RequireNuGetAudit=true
dotnet build dotnet/ProjectThalita.sln -c Release --no-restore -m:1
$env:THALITA_REPO_ROOT = (Get-Location).Path
$env:THALITA_TEST_ROOT = Join-Path $env:TEMP 'MyTali-TestData'
& ./dotnet/tests/Thalita.Tests/bin/Release/net10.0-windows/Thalita.Tests.exe -trait- 'Category=Integration'
```

Para gerar um payload de desenvolvimento autocontido:

```powershell
dotnet publish dotnet/src/Thalita.UI/Thalita.UI.csproj -c Release -r win-x64 --self-contained true -o artifacts/development
```

A saída sem assinatura serve para Simulação. My Tali é a marca e MyTali.exe é o executável. ProjectThalita identifica a solução e as pastas de dados. Thalita.* identifica bibliotecas e binários internos, incluindo Thalita.Broker.exe. Os nomes internos só podem mudar com migração documentada. Os 89 itens e 33 executores têm como referência OriginalCatalog.json e validation/original-executors.json. A base local do consultor fica em knowledge-base/knowledge-base.json. Consulte o [checklist](RELEASE_CHECKLIST.md) para validar a saída. Não retire as verificações de identidade, caminho protegido e integridade do Broker. A aplicação real depende de parâmetros de assinatura e instalação válidos; simulação e testes não autorizam mudanças no computador.

## Fonte modificada e builds próprias

Os parâmetros BrokerSignerThumbprint e BrokerExpectedSha256 são configuráveis na compilação. Um mantenedor de uma versão modificada pode usar sua própria identidade de assinatura e o hash do seu Broker, preservando o mesmo modelo de validação. Nenhuma chave privada do autor é necessária para modificar a fonte, e nenhuma é publicada.

A sequência de release é assinar o Broker, calcular o hash de seu executável assinado, compilar a interface com esse hash e o identificador do signatário e então assiná-la. Assinaturas de teste não equivalem a confiança pública. Consulte SIGNING.md antes de distribuir binários.

Os scripts em installer/ incluem receitas para Inno Setup e verificações de release. Inno Setup 6/7 deve ser obtido do fornecedor oficial. installer/build-desktop.ps1 bloqueia o empacotamento de release quando faltam gates e evidências; o ledger público inicia pendente. Não marque gates como verdadeiros somente para gerar um instalador.

Inclua LICENSE, INTELLECTUAL_PROPERTY.md, THIRD_PARTY_NOTICES.md e licenses/ em distribuições, além dos documentos operacionais indicados pelo instalador. Disponibilize a fonte correspondente a cada binário publicado, conforme a GPL-3.0. O CI desta publicação apenas compila e testa; não publica uma release assinada automaticamente.

## Gerar a beta com sua identidade local

Com um certificado de assinatura de código já configurado no seu perfil e Inno Setup instalado, execute no Windows:

```powershell
& ./installer/Build-Local-Beta.cmd SEU_THUMBPRINT 'C:/caminho/para/ISCC.exe'
```

O comando compila o Broker, assina-o, embute seu hash e signatário na interface, assina a interface, compara as 89 definições com a fixture original e empacota uma beta com os documentos GPL. O instalador recebe assinatura local e são gerados SHA256SUMS.txt e LEIA-ME.txt. A receita não cria ou importa certificados, não altera a política de execução e não aplica otimizações.

O resultado fica em artifacts/beta-local, em uma pasta própria para cada execução. O recibo distribution-receipt.json identifica o resultado. Essa receita é exclusiva de beta e não marca os gates de produção como aprovados. Uma assinatura local não garante execução no computador de outro usuário. Teste a instalação e o caminho UI/Broker antes de tratar qualquer versão como estável.
