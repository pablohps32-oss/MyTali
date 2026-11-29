# Metodologia de análise PresentMon — My Tali

## Benchmark original de CPU por path tracing

O Laboratório também inclui um renderizador monocromático próprio. Ele usa uma cena fixa original com iluminação global por caminhos, sombras, materiais difusos, metal, vidro dielétrico e uma fonte emissiva; a CPU calcula cada amostra sem usar a GPU para renderizar.

A execução de referência usa resolução de 960×540, 1.024 amostras por pixel e tiles de 32×32 pixels processados do centro para as bordas. A sequência pseudoaleatória é derivada de coordenadas do pixel, índice da amostra e passada, permitindo repetição determinística entre single-core e multi-core. A pontuação declarada é `amostras processadas por segundo ÷ 10.000`. Ela só é publicada para uma passada concluída ou um teste sustentado concluído e não deve ser comparada diretamente com FPS, benchmarks de outros motores ou hardware sem controlar condições.

Uma passada de referência contém 530.841.600 amostras. O modo sustentado executa por pelo menos 600 segundos. A medição de tempo inclui o trabalho do renderizador e sofre influência de aquecimento, escalonamento, energia, processos em segundo plano e refrigeração. O aplicativo não força plano de energia, não altera configurações do Windows e permite cancelar. Cancelamentos preservam a prévia parcial, mas não geram score nem entrada de histórico.

O teste pode elevar a utilização e temperatura da CPU, ruído e consumo. Feche tarefas pesadas, acompanhe o resfriamento do equipamento e cancele se houver comportamento anormal. A suíte automatizada usa cenas reduzidas para validar determinismo, contagem, fórmula, cancelamento e persistência; isso não demonstra estabilidade térmica nem fornece resultado de desempenho de uma máquina real. A execução de referência e a duração sustentada ainda precisam ser medidas em hardware físico.

Os relatórios offline JSON e HTML podem incluir até 100 entradas concluídas desse histórico local. A seção registra a configuração e os valores medidos sem deduzir resultados ausentes; entradas com duração, contagens ou taxas inválidas são descartadas. O modelo do processador continua visível como os demais modelos de hardware; caminhos, endereços e identificadores reconhecidos passam pelo sanitizador do relatório.

## Teste gráfico de carga da GPU Direct3D 11

O ensaio GPU desenha uma cena original de torus e fios geométricos em Direct3D 11. Os níveis Normal/Alta/Extrema mudam a quantidade de geometria, as iterações de pixel shader e as passagens de sobreposição. A saída pode ser renderizada em 1280×720, 1920×1080, 2560×1440 ou no tamanho da superfície em tela cheia. MSAA Off/4x/8x é usado em buffers Direct3D reais; a combinação de amostras para cor e profundidade precisa ser suportada pelo adaptador em uso.

O contador exibido como “desenhos enviados/s” mede quantas chamadas de desenho o WPF entregou por segundo. Não é FPS apresentado no monitor nem FPS de jogo; PresentMon/ETW continuam sendo a fonte do intervalo de apresentações de jogos. Temperatura, uso e potência vêm dos sensores que LibreHardwareMonitor fornece, e podem ser “Indisponível”. Como o componente WPF escolhe o adaptador Direct3D padrão e o coletor de sensores pode expor várias GPUs, as leituras não são associadas com precisão à placa que desenha; para a proteção, a temperatura usa o maior valor recente entre as GPUs reconhecidas.

O início requer autorização explícita, temperatura GPU recente e limite escolhido. A coleta do mesmo objeto central de sensores ocorre em segundo plano, aproximadamente a cada segundo; o watchdog encerra o envio de novos quadros ao alcançar o limite, ficar sem leitura válida, falhar o leitor, completar a duração ou receber cancelamento/Esc/fechamento. Uma chamada de driver já submetida não pode ser retirada do dispositivo; como em qualquer teste de carga, um driver travado pode demorar a responder. O ensaio não altera clocks, tensão, proteção térmica ou configurações persistentes do Windows. Compilação/testes de política não substituem smoke visual, teste térmico em GPU física ou VM com adaptador e sensor compatíveis.

## Dados usados

O comparador lê tempos de quadro e métricas opcionais do CSV PresentMon. Quando presentes, preserva `MsCPUBusy`/`CPUBusy`, `MsCPUWait`/`CPUWait`, `MsGPUBusy`/`GPUBusy`, `MsGPUTime`/`GPUTime` e `MsGPUWait`/`GPUWait`. A disponibilidade depende da versão, do modo de captura e das opções utilizadas.

O PresentMon descreve CPU Busy como o tempo que a CPU trabalhou na geração do quadro, CPU Wait como o tempo aguardando o início do próximo quadro e GPU Busy como o tempo em que a GPU executou trabalho do processo. São tempos associados a quadros; não equivalem à porcentagem global de uso do processador ou da placa de vídeo.

Uma média opcional só é considerada disponível quando pelo menos 90% dos quadros válidos contêm um valor numérico finito para aquela métrica. Se a cobertura for menor, o My Tali mostra a métrica como indisponível e não a usa para classificar.

## FPS médio, 1% low e 0,1% low

O My Tali ordena os frametimes válidos e calcula percentis com interpolação linear no índice `p × (N − 1)`. O **1% low** é `1000 ÷ P99` e o **0,1% low** é `1000 ÷ P99,9`, em FPS. Esses valores são o inverso de um frametime de cauda; não são a média aritmética dos FPS dos 1% ou 0,1% quadros mais lentos. P95 e P99 também permanecem disponíveis como frametime em milissegundos.

O 0,1% low é sensível ao número de quadros e a eventos isolados. A tela avisa quando a captura tem menos de 10.000 quadros, pois essa cauda representa menos de aproximadamente dez quadros; o aviso orienta a leitura e não invalida a captura nem prova estabilidade. O histórico, os relatórios JSON/HTML e o CSV local mantêm a métrica sem enviar dados à internet.

Fontes primárias: [métricas e colunas CSV do aplicativo PresentMon Capture](https://github.com/GameTechDev/PresentMon/blob/main/README-CaptureApplication.md) e [colunas CSV e opções do PresentMon Console](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md).

## Cálculo do indício

1. A duração média do quadro é `1000 / FPS médio`, em milissegundos.
2. O My Tali compara o tempo médio CPUBusy ou GPUBusy com essa duração: `Busy médio / duração média do quadro × 100`.
3. São exigidos pelo menos 120 quadros válidos e cinco segundos de captura.
4. Um indício de trabalho da CPU é mostrado com confiança baixa quando CPUBusy atinge 90% do tempo médio por quadro, GPUBusy está ausente ou abaixo de 80%, e CPU Wait não ultrapassa 20% quando disponível.
5. Um indício de pressão da GPU é mostrado com confiança moderada quando GPUBusy atinge 90% do tempo médio por quadro e CPUBusy está ausente ou abaixo de 80%.
6. Se CPU Busy e GPU Busy ficam altos ao mesmo tempo, a tela permanece inconclusiva porque os trabalhos podem se sobrepor. Amostras pequenas, valores ausentes ou tempos fora da faixa interpretável também não recebem classificação.
7. Uma cadência próxima a um limite comum (30–360 FPS) pode ser sinalizada como **compatível com limite de FPS**, sem alterar a classificação de gargalo. O padrão exige CPU Busy e GPU Busy abaixo de 80% do tempo médio por quadro, CPU Wait até 20% quando disponível, stutter até 2%, FPS médio e mediana dentro de 1,5% do limite, P95 estável em relação à mediana e P99 até 8% acima do tempo-alvo. Isso não identifica a origem: jogo, V-Sync, driver, monitor ou ferramenta externa podem produzir padrão semelhante.

## Contexto de recursos durante a captura

Enquanto PresentMon captura um PID, o My Tali coleta aproximadamente uma amostra por segundo de CPU global e memória física usada com APIs do Windows. O mesmo `LibreHardwareSensorCollector` já usado pela aba Sensores pode fornecer carga, temperatura, clock e potência da GPU. Nenhum leitor extra de sensores é iniciado. O resumo apresenta média e fração das amostras com CPU global ≥85%, RAM usada ≥90% e carga da GPU ≥90%; essas frações são de instantes amostrados, não porcentagem do tempo de quadro.

O contexto fica armazenado junto ao CSV no histórico local e pode ser incluído nos relatórios offline JSON/HTML schema v4. Na anonimização padrão, a captura do jogo não revela seu nome e os nomes das GPUs do contexto viram rótulos genéricos. Leituras ausentes continuam indisponíveis. O contexto é global, aproximado, não associado ao PID nem sincronizado a cada quadro; não é usado para afirmar causa do gargalo. VRAM e razões de limite térmico/energético permanecem sem diagnóstico.

## Captura local

O Laboratório pode iniciar o executável de console PresentMon que o usuário selecionar, restringindo a coleta ao PID da janela escolhida. A duração é de 1, 3, 5 minutos ou personalizada até 30 minutos. O My Tali passa `--process_id`, `--output_file`, `--timed`, `--terminate_after_timed`, `--terminate_on_proc_exit` e `--no_console_stats`; cada execução usa nome de sessão próprio e o cancelamento encerra somente esse processo auxiliar. Se o programa medido fechar, a captura termina para evitar continuar usando um PID que possa ser reutilizado.

O executável deve ser obtido pelo usuário de uma distribuição oficial do [projeto PresentMon](https://github.com/GameTechDev/PresentMon). Esta build não o inclui. O My Tali restringe o nome do arquivo a conter “PresentMon” e pede confirmação mostrando seu caminho, mas não valida sua assinatura nem consegue provar sua origem. O projeto upstream declara licença MIT; os termos e avisos da distribuição/binário específico e de suas dependências devem ser conferidos antes de qualquer redistribuição. A captura precisa de acesso à sessão ETW do Windows; se as permissões da conta forem insuficientes, PresentMon pode falhar. My Tali não eleva o processo automaticamente.

As capturas são gravadas no caminho local escolhido, lidas pelo parser existente e incluídas no histórico local quando válidas. Um CSV parcial de captura cancelada permanece no disco para inspeção; ele só entra no histórico se contiver dados suficientes para a metodologia. Nenhum dado é enviado para a internet.

## Limites

- A porcentagem apresentada é uma relação de tempo por quadro, não utilização média do recurso.
- O método só sinaliza um padrão compatível com limite de FPS sob condições conservadoras; não determina sincronização, espera do driver ou a origem do limite. Contexto global não comprova saturação de threads nem pressão de RAM/VRAM. Leituras de temperatura, clocks e potência não são associadas ao processo nem ao quadro e não determinam limitação térmica/energética.
- A captura usa um processo externo e depende da versão PresentMon selecionada, permissões ETW, API gráfica e driver; nenhum desempenho ou compatibilidade universal é garantido. A interface e a captura ainda precisam de smoke test em jogos reais e máquinas diferentes.
- Um indício não prova que substituir CPU/GPU trará ganho. Repita a cena com condições controladas e compare resolução/qualidade antes de tirar conclusões.
- Colunas que não existem no CSV continuam indisponíveis; nenhuma média ou valor é estimado para preencher lacunas.
