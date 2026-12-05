# Desinstalar o My Tali

1. Abra o histórico do My Tali se quiser reverter algum ajuste. A reversão depende de um registro válido de cada operação.
2. Encerre as operações em andamento. Use a opção em **Ajustes** ou **Configurações do Windows > Aplicativos > Aplicativos instalados > My Tali**. O desinstalador da instalação padrão é `unins000.exe`.
3. Confira a confirmação e a opção de manter os dados. Por padrão, preserve `%LOCALAPPDATA%\ProjectThalita` e `%ProgramData%\ProjectThalita` para manter histórico e quarentena.

A exclusão explícita dos dados remove os registros de recuperação que estiverem nessas pastas. Confira antes se precisa restaurar arquivos da quarentena ou consultar o diário. A desinstalação e a reversão são operações separadas.

Para uma publicação portátil de desenvolvimento, encerre pela bandeja e remova a pasta de saída indicada em [BUILD_WINDOWS.md](BUILD_WINDOWS.md). Valide um novo desinstalador em ambiente descartável seguindo o [checklist](RELEASE_CHECKLIST.md).
