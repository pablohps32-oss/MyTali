using System;
using System.Collections.Generic;
using System.Linq;
using Thalita.Core;

namespace Thalita.UI;

/// <summary>
/// First-party translations for the shared shell and the most-used navigation,
/// preferences, and section labels. Untranslated technical explanations fall
/// back to their Portuguese source instead of being guessed or hidden.
/// </summary>
public static class UiTextCatalog
{
    private static readonly string[] Cultures = UiLanguageCatalog.All.Select(x => x.CultureName).ToArray();
    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Tables = BuildTables();

    public static string Translate(string source, string? cultureName)
    {
        string culture = UiLanguageCatalog.Normalize(cultureName);
        if (culture == "pt-BR" || !Tables.TryGetValue(culture, out IReadOnlyDictionary<string, string>? table))
            return source;

        return table.TryGetValue(source, out string? translated) ? translated : source;
    }

    public static bool HasTranslation(string source, string? cultureName)
    {
        string culture = UiLanguageCatalog.Normalize(cultureName);
        return culture == "pt-BR" || (Tables.TryGetValue(culture, out IReadOnlyDictionary<string, string>? table) && table.ContainsKey(source));
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> BuildTables()
    {
        var tables = Cultures.ToDictionary(
            culture => culture,
            _ => (IDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal));

        var russianTranslations = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Simulação ligada · sem alterações"] = "Симуляция включена · без изменений",
            ["Aplicação real · acesso desta janela"] = "Реальное применение · доступ только в этом окне",
            ["Simulação"] = "Симуляция",
            ["Termos"] = "Условия",
            ["Termos Aceitos"] = "Условия приняты",
            ["Aceitar Termos (!)"] = "Принять условия (!)",
            ["Recoletar"] = "Обновить данные",
            ["Verificar segurança"] = "Проверить безопасность",
            ["Última atividade: nenhuma registrada"] = "Последняя активность: записей нет",
            ["Ver detalhes do registro"] = "Показать подробности журнала",
            ["Ocultar detalhes"] = "Скрыть подробности",
            ["Preferências"] = "Настройки",
            ["Idioma da interface"] = "Язык интерфейса",
            ["Escolha um idioma. A interface principal e os comandos comuns serão atualizados; explicações técnicas ainda podem aparecer em português."] = "Выберите язык. Основные элементы и команды будут переведены; некоторые технические пояснения могут остаться на португальском.",
            ["Aparência"] = "Внешний вид",
            ["Assistente"] = "Мастер",
            ["Memória"] = "Память",
            ["Internet e USB"] = "Интернет и USB",
            ["Dispositivos"] = "Устройства",
            ["Avançado"] = "Дополнительно",
            ["Seu computador, em um só lugar"] = "Информация о компьютере в одном месте",
            ["Acesso rápido"] = "Быстрый доступ",
            ["Otimização"] = "Оптимизация",
            ["Limpeza segura"] = "Безопасная очистка",
            ["Diagnóstico e segurança"] = "Диагностика и безопасность",
            ["Laboratório de desempenho"] = "Лаборатория производительности",
            ["Consultor local"] = "Локальный помощник",
            ["Histórico de atividades"] = "История действий",
            ["Mais ferramentas"] = "Другие инструменты",
            ["Sobre o My Tali"] = "О My Tali",
            ["Entender detalhes"] = "Подробнее",
            ["Criar pacote rápido de suporte"] = "Создать краткий пакет поддержки",
            ["Atualizar lista da quarentena"] = "Обновить список карантина",
            ["Pular etapa"] = "Пропустить этап",
            ["Voltar"] = "Назад",
            ["Cancelar Assistente"] = "Отменить мастер",
            ["Não foi possível ler os dados do computador"] = "Не удалось прочитать данные компьютера",
            ["Dados do computador indisponíveis"] = "Данные компьютера недоступны",
            ["Sobre os dados"] = "О данных",
            ["Ajuste a experiência sem reiniciar o aplicativo."] = "Настройте приложение без перезапуска.",
            ["Tema atual: {0}. Use o botão de sol ou lua na barra superior para alternar entre claro e escuro."] = "Текущая тема: {0}. Используйте кнопку солнца или луны сверху, чтобы переключить светлую или тёмную тему.",
            ["Objetivo lembrado: {0}. Essa preferência é salva localmente junto com a referência da última sessão concluída."] = "Сохранённая цель: {0}. Настройка хранится локально вместе со ссылкой на последнюю завершённую сессию.",
            ["O aplicativo sempre abre em Simulação. A autorização real vale somente enquanto esta janela e o Broker autorizado permanecerem ativos; ao abrir de novo, o UAC precisa ser confirmado novamente."] = "Приложение всегда запускается в режиме симуляции. Реальное разрешение действует, пока открыто это окно и работает авторизованный Broker; при следующем запуске UAC нужно подтвердить снова.",
            ["Pablo H. P. Silva · codinome Sable. Criação e desenvolvimento do projeto."] = "Pablo H. P. Silva · псевдоним Sable. Автор и разработчик проекта.",
            ["Thalita Azevedo d M inspirou o nome e a homenagem do projeto."] = "Thalita Azevedo d M вдохновила название проекта и посвящение.",
            ["O consultor e os relatórios são processados localmente. O aplicativo não envia automaticamente informações do computador para servidores."] = "Консультант и отчёты обрабатываются локально. Приложение не отправляет данные компьютера на серверы автоматически.",
            ["Última atividade"] = "Последняя активность",
            ["autorizado nesta janela"] = "разрешено в этом окне",
            ["inativo; simulação não precisa dele"] = "неактивен; для симуляции не требуется",
            ["sem resposta"] = "нет ответа",
            ["Aplicação real"] = "Реальное применение",
            ["Simulação: nenhuma alteração será aplicada."] = "Симуляция: изменения применяться не будут.",
            ["Ações reais usam somente comandos autorizados do Broker e pedem confirmação quando necessário."] = "Реальные действия используют только разрешённые команды Broker и запрашивают подтверждение при необходимости.",
            ["Consulta o Defender, a proteção em tempo real e ameaças. Não inicia uma verificação de arquivos."] = "Проверяет Defender, защиту в реальном времени и угрозы. Сканирование файлов не запускается.",
            ["Os dados de hardware são coletados localmente e exibidos apenas quando a leitura é confirmada."] = "Данные оборудования собираются локально и отображаются только после подтверждения чтения.",
            ["Alternar tema"] = "Переключить тему",
            ["Abrir My Tali"] = "Открыть My Tali",
            ["Sair"] = "Выйти",
            ["Claro"] = "Светлая",
            ["Escuro"] = "Тёмная",
            ["Automático"] = "Автоматическая",
            ["Tema {0} ativo · clique para mudar para o tema {1}"] = "Тема «{0}» включена · нажмите, чтобы выбрать тему «{1}»",
            ["Criador e titular"] = "Автор и владелец",
            ["Inspiração"] = "Вдохновение",
            ["Homenagem · Provérbios 4:7"] = "Посвящение · Притчи 4:7",
            ["Versão {0} · aplicativo local para diagnóstico, desempenho e manutenção cuidadosa do Windows."] = "Версия {0} · локальное приложение для диагностики, производительности и бережного обслуживания Windows."
        };

        void Add(string source, params string[] translations)
        {
            string[] targetCultures = translations.Length == Cultures.Length
                ? Cultures
                : translations.Length == Cultures.Length - 1
                    ? Cultures.Where(culture => culture != "ru").ToArray()
                    : Array.Empty<string>();
            if (targetCultures.Length == 0 || (targetCultures.Length != translations.Length && !russianTranslations.ContainsKey(source)))
                throw new InvalidOperationException($"Translation row for '{source}' has the wrong number of cultures.");
            for (int index = 0; index < translations.Length; index++)
                if (!string.IsNullOrWhiteSpace(translations[index]))
                    tables[targetCultures[index]][source] = translations[index];
            if (translations.Length == Cultures.Length - 1)
                tables["ru"][source] = russianTranslations[source];
        }

        // Culture order follows UiLanguageCatalog.All: cs, de, es, fr, it,
        // ja, ko, pl, pt-BR, ru, tr, zh-Hans, zh-Hant.
        Add("Inteligência e desempenho para Windows 11",
            "Inteligence a výkon pro Windows 11", "Intelligenz und Leistung für Windows 11", "Inteligencia y rendimiento para Windows 11", "Intelligence et performances pour Windows 11", "Intelligenza e prestazioni per Windows 11", "Windows 11 のインテリジェンスとパフォーマンス", "Windows 11 지능 및 성능", "Inteligencja i wydajność dla Windows 11", "Inteligência e desempenho para Windows 11", "Windows 11 için zeka ve performans", "Интеллект и производительность для Windows 11", "Windows 11 智能与性能", "Windows 11 智慧與效能");
        Add("Início", "Domů", "Start", "Inicio", "Accueil", "Home", "ホーム", "홈", "Start", "Início", "Ana sayfa", "Главная", "主页", "首頁");
        Add("Armazenamento", "Úložiště", "Speicher", "Almacenamiento", "Stockage", "Archiviazione", "ストレージ", "저장소", "Pamięć masowa", "Armazenamento", "Depolama", "Хранилище", "存储", "儲存空間");
        Add("Otimizar", "Optimalizovat", "Optimieren", "Optimizar", "Optimiser", "Ottimizza", "最適化", "최적화", "Optymalizuj", "Otimizar", "İyileştir", "Оптимизация", "优化", "最佳化");
        Add("Limpeza", "Čištění", "Bereinigung", "Limpieza", "Nettoyage", "Pulizia", "クリーンアップ", "정리", "Czyszczenie", "Limpeza", "Temizlik", "Очистка", "清理", "清理");
        Add("Diagnóstico", "Diagnostika", "Diagnose", "Diagnóstico", "Diagnostic", "Diagnostica", "診断", "진단", "Diagnostyka", "Diagnóstico", "Tanılama", "Диагностика", "诊断", "診斷");
        Add("Desempenho", "Výkon", "Leistung", "Rendimiento", "Performances", "Prestazioni", "パフォーマンス", "성능", "Wydajność", "Desempenho", "Performans", "Производительность", "性能", "效能");
        Add("Mais", "Více", "Mehr", "Más", "Plus", "Altro", "その他", "더 보기", "Więcej", "Mais", "Daha fazla", "Ещё", "更多", "更多");
        Add("Sobre", "O aplikaci", "Über", "Acerca de", "À propos", "Informazioni", "このアプリについて", "정보", "O programie", "Sobre", "Hakkında", "关于", "关于", "關於");
        Add("Simulação ligada · sem alterações", "Simulace zapnuta · bez změn", "Simulation aktiv · keine Änderungen", "Simulación activada · sin cambios", "Simulation activée · aucune modification", "Simulazione attiva · nessuna modifica", "シミュレーション有効 · 変更なし", "시뮬레이션 켜짐 · 변경 없음", "Symulacja włączona · bez zmian", "Simulação ligada · sem alterações", "Simülasyon açık · değişiklik yok", "模拟已开启 · 未更改", "模擬已開啟 · 未變更");
        Add("Aplicação real · acesso desta janela", "Skutečné použití · oprávnění tohoto okna", "Echte Anwendung · Berechtigung dieses Fensters", "Aplicación real · autorización de esta ventana", "Application réelle · autorisation de cette fenêtre", "Applicazione reale · autorizzazione di questa finestra", "実適用 · このウィンドウの許可", "실제 적용 · 이 창의 권한", "Rzeczywiste zastosowanie · uprawnienie tego okna", "Aplicação real · acesso desta janela", "Gerçek uygulama · bu pencerenin izni", "实际应用 · 此窗口授权", "實際套用 · 此視窗授權");
        Add("Simulação", "Simulace", "Simulation", "Simulación", "Simulation", "Simulazione", "シミュレーション", "시뮬레이션", "Symulacja", "Simulação", "Simülasyon", "模拟", "模擬");
        Add("Termos", "Podmínky", "Bedingungen", "Términos", "Conditions", "Termini", "規約", "약관", "Warunki", "Termos", "Koşullar", "条款", "條款");
        Add("Termos Aceitos", "Podmínky přijaty", "Bedingungen akzeptiert", "Términos aceptados", "Conditions acceptées", "Termini accettati", "規約に同意済み", "약관 동의됨", "Warunki zaakceptowane", "Termos Aceitos", "Koşullar kabul edildi", "已接受条款", "已接受條款");
        Add("Aceitar Termos (!)", "Přijmout podmínky (!)", "Bedingungen akzeptieren (!)", "Aceptar términos (!)", "Accepter les conditions (!)", "Accetta i termini (!)", "規約に同意 (!)", "약관 동의 (!)", "Zaakceptuj warunki (!)", "Aceitar Termos (!)", "Koşulları kabul et (!)", "接受条款 (!)", "接受條款 (!)");
        Add("Recoletar", "Znovu načíst", "Neu erfassen", "Actualizar datos", "Actualiser", "Aggiorna dati", "再収集", "다시 수집", "Zbierz ponownie", "Recoletar", "Yeniden topla", "重新采集", "重新收集");
        Add("Verificar segurança", "Zkontrolovat zabezpečení", "Sicherheit prüfen", "Verificar seguridad", "Vérifier la sécurité", "Verifica sicurezza", "セキュリティを確認", "보안 확인", "Sprawdź zabezpieczenia", "Verificar segurança", "Güvenliği denetle", "检查安全", "檢查安全性");
        Add("Última atividade: nenhuma registrada", "Poslední aktivita: žádná", "Letzte Aktivität: keine erfasst", "Última actividad: ninguna registrada", "Dernière activité : aucune", "Ultima attività: nessuna registrata", "最近の操作: なし", "최근 활동: 기록 없음", "Ostatnia aktywność: brak", "Última atividade: nenhuma registrada", "Son etkinlik: kayıt yok", "最近活动：无记录", "最近活動：無記錄");
        Add("Ver detalhes do registro", "Zobrazit podrobnosti záznamu", "Protokolldetails anzeigen", "Ver detalles del registro", "Voir les détails du journal", "Mostra dettagli registro", "ログの詳細を表示", "기록 세부 정보 보기", "Pokaż szczegóły dziennika", "Ver detalhes do registro", "Günlük ayrıntılarını göster", "查看日志详情", "檢視記錄詳細資料");
        Add("Ocultar detalhes", "Skrýt podrobnosti", "Details ausblenden", "Ocultar detalles", "Masquer les détails", "Nascondi dettagli", "詳細を隠す", "세부 정보 숨기기", "Ukryj szczegóły", "Ocultar detalhes", "Ayrıntıları gizle", "隐藏详情", "隱藏詳細資料");
        Add("Preferências", "Předvolby", "Einstellungen", "Preferencias", "Préférences", "Preferenze", "設定", "환경설정", "Preferencje", "Preferências", "Tercihler", "偏好设置", "偏好設定");
        Add("Idioma da interface", "Jazyk rozhraní", "Anzeigesprache", "Idioma de la interfaz", "Langue de l’interface", "Lingua dell’interfaccia", "画面の言語", "인터페이스 언어", "Język interfejsu", "Idioma da interface", "Arayüz dili", "界面语言", "介面語言");
        Add("Escolha um idioma. A interface principal e os comandos comuns serão atualizados; explicações técnicas ainda podem aparecer em português.", "Vyberte jazyk. Hlavní rozhraní a běžné příkazy se aktualizují; technická vysvětlení se mohou stále zobrazovat v portugalštině.", "Wählen Sie eine Sprache. Die Hauptoberfläche und gängige Befehle werden aktualisiert; technische Erläuterungen können weiterhin auf Portugiesisch erscheinen.", "Elija un idioma. Se actualizarán la interfaz principal y los comandos comunes; algunas explicaciones técnicas pueden seguir en portugués.", "Choisissez une langue. L’interface principale et les commandes courantes seront mises à jour ; certaines explications techniques peuvent rester en portugais.", "Scegli una lingua. L’interfaccia principale e i comandi comuni verranno aggiornati; alcune spiegazioni tecniche possono restare in portoghese.", "言語を選択してください。主要画面と一般的な操作を更新します。技術的な説明はポルトガル語のままの場合があります。", "언어를 선택하세요. 주요 화면과 일반 명령이 바뀝니다. 일부 기술 설명은 포르투갈어로 표시될 수 있습니다.", "Wybierz język. Główny interfejs i typowe polecenia zostaną zaktualizowane; część objaśnień technicznych może pozostać po portugalsku.", "Escolha um idioma. A interface principal e os comandos comuns serão atualizados; explicações técnicas ainda podem aparecer em português.", "Bir dil seçin. Ana arayüz ve yaygın komutlar güncellenir; teknik açıklamaların bazıları Portekizce kalabilir.", "选择语言。主界面和常用命令会更新；部分技术说明仍可能显示为葡萄牙语。", "選擇語言。主要介面和常用命令會更新；部分技術說明仍可能以葡萄牙文顯示。");
        Add("Aparência", "Vzhled", "Darstellung", "Apariencia", "Apparence", "Aspetto", "外観", "모양", "Wygląd", "Aparência", "Görünüm", "外观", "外觀");
        Add("Assistente", "Průvodce", "Assistent", "Asistente", "Assistant", "Assistente", "アシスタント", "도우미", "Asystent", "Assistente", "Asistan", "向导", "精靈");
        Add("Memória", "Paměť", "Arbeitsspeicher", "Memoria", "Mémoire", "Memoria", "メモリ", "메모리", "Pamięć", "Memória", "Bellek", "内存", "記憶體");
        Add("Internet e USB", "Internet a USB", "Internet und USB", "Internet y USB", "Internet et USB", "Internet e USB", "インターネットとUSB", "인터넷 및 USB", "Internet i USB", "Internet e USB", "İnternet ve USB", "网络和 USB", "網路和 USB");
        Add("Dispositivos", "Zařízení", "Geräte", "Dispositivos", "Appareils", "Dispositivi", "デバイス", "장치", "Urządzenia", "Dispositivos", "Aygıtlar", "设备", "裝置");
        Add("Avançado", "Pokročilé", "Erweitert", "Avanzado", "Avancé", "Avanzate", "詳細設定", "고급", "Zaawansowane", "Avançado", "Gelişmiş", "高级", "進階");
        Add("Seu computador, em um só lugar", "Váš počítač na jednom místě", "Ihr PC an einem Ort", "Tu PC en un solo lugar", "Votre ordinateur en un seul endroit", "Il tuo PC in un unico posto", "PCの情報をひと目で", "한곳에서 보는 내 PC", "Twój komputer w jednym miejscu", "Seu computador, em um só lugar", "Bilgisayarınız tek bir yerde", "电脑信息，一目了然", "電腦資訊，一目了然");
        Add("Acesso rápido", "Rychlý přístup", "Schnellzugriff", "Acceso rápido", "Accès rapide", "Accesso rapido", "クイックアクセス", "빠른 액세스", "Szybki dostęp", "Acesso rápido", "Hızlı erişim", "快速访问", "快速存取");
        Add("Otimização", "Optimalizace", "Optimierung", "Optimización", "Optimisation", "Ottimizzazione", "最適化", "최적화", "Optymalizacja", "Otimização", "İyileştirme", "优化", "最佳化");
        Add("Limpeza segura", "Bezpečné čištění", "Sichere Bereinigung", "Limpieza segura", "Nettoyage sécurisé", "Pulizia sicura", "安全なクリーンアップ", "안전한 정리", "Bezpieczne czyszczenie", "Limpeza segura", "Güvenli temizlik", "安全清理", "安全清理");
        Add("Diagnóstico e segurança", "Diagnostika a zabezpečení", "Diagnose und Sicherheit", "Diagnóstico y seguridad", "Diagnostic et sécurité", "Diagnostica e sicurezza", "診断とセキュリティ", "진단 및 보안", "Diagnostyka i zabezpieczenia", "Diagnóstico e segurança", "Tanılama ve güvenlik", "诊断与安全", "診斷與安全性");
        Add("Laboratório de desempenho", "Laboratoř výkonu", "Leistungslabor", "Laboratorio de rendimiento", "Laboratoire de performances", "Laboratorio prestazioni", "パフォーマンスラボ", "성능 실험실", "Laboratorium wydajności", "Laboratório de desempenho", "Performans laboratuvarı", "性能实验室", "效能實驗室");
        Add("Consultor local", "Místní poradce", "Lokaler Berater", "Asesor local", "Conseiller local", "Consulente locale", "ローカルアドバイザー", "로컬 도우미", "Lokalny konsultant", "Consultor local", "Yerel danışman", "本地顾问", "本機顧問");
        Add("Histórico de atividades", "Historie aktivit", "Aktivitätsverlauf", "Historial de actividad", "Historique des activités", "Cronologia attività", "操作履歴", "활동 기록", "Historia aktywności", "Histórico de atividades", "Etkinlik geçmişi", "活动历史", "活動記錄");
        Add("Mais ferramentas", "Další nástroje", "Weitere Werkzeuge", "Más herramientas", "Plus d’outils", "Altri strumenti", "その他のツール", "추가 도구", "Więcej narzędzi", "Mais ferramentas", "Diğer araçlar", "更多工具", "更多工具");
        Add("Sobre o My Tali", "O aplikaci My Tali", "Über My Tali", "Acerca de My Tali", "À propos de My Tali", "Informazioni su My Tali", "My Tali について", "My Tali 정보", "O My Tali", "Sobre o My Tali", "My Tali hakkında", "关于 My Tali", "關於 My Tali");
        Add("Internet e USB", "Internet a USB", "Internet und USB", "Internet y USB", "Internet et USB", "Internet e USB", "インターネットとUSB", "인터넷 및 USB", "Internet i USB", "Internet e USB", "İnternet ve USB", "网络和 USB", "網路和 USB");
        Add("Entender detalhes", "Zobrazit podrobnosti", "Details verstehen", "Ver detalles", "Comprendre les détails", "Comprendi i dettagli", "詳細を見る", "세부 정보 이해", "Pokaż szczegóły", "Entender detalhes", "Ayrıntıları anla", "了解详情", "瞭解詳細資料");
        Add("Criar pacote rápido de suporte", "Vytvořit rychlý balíček podpory", "Schnelles Supportpaket erstellen", "Crear paquete rápido de soporte", "Créer un dossier de support rapide", "Crea pacchetto di supporto rapido", "サポートパッケージを作成", "빠른 지원 패키지 만들기", "Utwórz szybki pakiet pomocy", "Criar pacote rápido de suporte", "Hızlı destek paketi oluştur", "创建快速支持包", "建立快速支援套件");
        Add("Atualizar lista da quarentena", "Aktualizovat seznam karantény", "Quarantäneliste aktualisieren", "Actualizar lista de cuarentena", "Actualiser la liste de quarantaine", "Aggiorna elenco quarantena", "隔離リストを更新", "격리 목록 새로 고침", "Odśwież listę kwarantanny", "Atualizar lista da quarentena", "Karantina listesini güncelle", "刷新隔离列表", "重新整理隔離清單");
        Add("Pular etapa", "Přeskočit krok", "Schritt überspringen", "Omitir paso", "Passer l’étape", "Salta passaggio", "この手順をスキップ", "단계 건너뛰기", "Pomiń krok", "Pular etapa", "Adımı atla", "跳过步骤", "略過步驟");
        Add("Voltar", "Zpět", "Zurück", "Volver", "Retour", "Indietro", "戻る", "뒤로", "Wstecz", "Voltar", "Geri", "返回", "返回");
        Add("Cancelar Assistente", "Zrušit průvodce", "Assistent abbrechen", "Cancelar asistente", "Annuler l’assistant", "Annulla assistente", "アシスタントをキャンセル", "도우미 취소", "Anuluj asystenta", "Cancelar Assistente", "Asistanı iptal et", "取消向导", "取消精靈");
        Add("Não foi possível ler os dados do computador", "Nepodařilo se načíst údaje o počítači", "Computerdaten konnten nicht gelesen werden", "No se pudieron leer los datos del equipo", "Impossible de lire les données de l’ordinateur", "Impossibile leggere i dati del computer", "PC情報を読み取れませんでした", "컴퓨터 정보를 읽을 수 없습니다", "Nie można odczytać danych komputera", "Não foi possível ler os dados do computador", "Bilgisayar verileri okunamadı", "无法读取电脑数据", "無法讀取電腦資料");
        Add("Dados do computador indisponíveis", "Údaje o počítači nejsou k dispozici", "Computerdaten nicht verfügbar", "Datos del equipo no disponibles", "Données de l’ordinateur indisponibles", "Dati del computer non disponibili", "PC情報を利用できません", "컴퓨터 데이터를 사용할 수 없음", "Dane komputera niedostępne", "Dados do computador indisponíveis", "Bilgisayar verileri kullanılamıyor", "电脑数据不可用", "無法取得電腦資料");
        Add("Sobre os dados", "O datech", "Über die Daten", "Acerca de los datos", "À propos des données", "Informazioni sui dati", "データについて", "데이터 안내", "O danych", "Sobre os dados", "Veriler hakkında", "关于数据", "關於資料");
        Add("Ajuste a experiência sem reiniciar o aplicativo.", "Upravte prostředí bez restartování aplikace.", "Passen Sie die Nutzung an, ohne die App neu zu starten.", "Ajuste la experiencia sin reiniciar la aplicación.", "Personnalisez l’expérience sans redémarrer l’application.", "Personalizza l’esperienza senza riavviare l’applicazione.", "アプリを再起動せずに設定を変更できます。", "앱을 다시 시작하지 않고 사용 환경을 조정하세요.", "Dostosuj działanie bez ponownego uruchamiania aplikacji.", "Ajuste a experiência sem reiniciar o aplicativo.", "Uygulamayı yeniden başlatmadan deneyimi ayarlayın.", "无需重启应用即可调整使用体验。", "不必重新啟動應用程式即可調整使用體驗。");
        Add("Tema atual: {0}. Use o botão de sol ou lua na barra superior para alternar entre claro e escuro.", "Aktuální motiv: {0}. Tlačítkem slunce nebo měsíce v horní liště přepnete světlý a tmavý režim.", "Aktuelles Design: {0}. Mit der Sonnen- oder Mondschaltfläche oben wechseln Sie zwischen Hell und Dunkel.", "Tema actual: {0}. Use el botón del sol o la luna en la barra superior para alternar entre claro y oscuro.", "Thème actuel : {0}. Utilisez le bouton soleil ou lune en haut pour passer du mode clair au mode sombre.", "Tema attuale: {0}. Usa il pulsante del sole o della luna in alto per alternare chiaro e scuro.", "現在のテーマ: {0}。上部の太陽または月のボタンで切り替えます。", "현재 테마: {0}. 상단의 해 또는 달 버튼으로 밝은 테마와 어두운 테마를 전환하세요.", "Bieżący motyw: {0}. Użyj przycisku słońca lub księżyca u góry, aby przełączyć jasny i ciemny motyw.", "Tema atual: {0}. Use o botão de sol ou lua na barra superior para alternar entre claro e escuro.", "Geçerli tema: {0}. Açık ve koyu tema arasında geçiş yapmak için üstteki güneş veya ay düğmesini kullanın.", "当前主题：{0}。使用顶部的太阳或月亮按钮切换浅色和深色主题。", "目前佈景主題：{0}。使用上方的太陽或月亮按鈕切換淺色與深色主題。");
        Add("Objetivo lembrado: {0}. Essa preferência é salva localmente junto com a referência da última sessão concluída.", "Zapamatovaný cíl: {0}. Tato předvolba se ukládá místně spolu s odkazem na poslední dokončenou relaci.", "Gemerkte Zielsetzung: {0}. Diese Einstellung wird zusammen mit der Referenz der letzten abgeschlossenen Sitzung lokal gespeichert.", "Objetivo recordado: {0}. Esta preferencia se guarda localmente junto con la referencia de la última sesión completada.", "Objectif mémorisé : {0}. Cette préférence est enregistrée localement avec la référence de la dernière session terminée.", "Obiettivo ricordato: {0}. Questa preferenza viene salvata localmente insieme al riferimento dell’ultima sessione completata.", "保存された目標: {0}。この設定は、最後に完了したセッションの参照情報とともにローカルに保存されます。", "기억된 목표: {0}. 이 설정은 마지막으로 완료된 세션 참조와 함께 로컬에 저장됩니다.", "Zapamiętany cel: {0}. To ustawienie jest zapisywane lokalnie wraz z odnośnikiem do ostatniej ukończonej sesji.", "Objetivo lembrado: {0}. Essa preferência é salva localmente junto com a referência da última sessão concluída.", "Hatırlanan hedef: {0}. Bu tercih, son tamamlanan oturumun başvurusuyla birlikte yerel olarak kaydedilir.", "已记住的目标：{0}。此偏好设置会与上次完成的会话记录一同保存在本地。", "已記住的目標：{0}。此偏好設定會與上次完成的工作階段記錄一併儲存在本機。");
        Add("O aplicativo sempre abre em Simulação. A autorização real vale somente enquanto esta janela e o Broker autorizado permanecerem ativos; ao abrir de novo, o UAC precisa ser confirmado novamente.", "Aplikace se vždy spouští v simulaci. Skutečné oprávnění platí pouze po dobu, kdy je toto okno a autorizovaný Broker aktivní; při dalším spuštění je nutné znovu potvrdit UAC.", "Die Anwendung startet immer im Simulationsmodus. Die reale Autorisierung gilt nur, solange dieses Fenster und der autorisierte Broker aktiv sind; beim nächsten Start muss UAC erneut bestätigt werden.", "La aplicación siempre se inicia en Simulación. La autorización real solo dura mientras esta ventana y el Broker autorizado estén activos; al volver a abrirla, hay que confirmar UAC otra vez.", "L’application démarre toujours en simulation. L’autorisation réelle reste valable uniquement tant que cette fenêtre et le Broker autorisé sont actifs ; l’UAC doit être confirmé au prochain démarrage.", "L’applicazione si avvia sempre in simulazione. L’autorizzazione reale vale solo mentre questa finestra e il Broker autorizzato sono attivi; all’avvio successivo è necessario confermare di nuovo UAC.", "アプリは常にシミュレーションで起動します。実適用の許可は、このウィンドウと認証済みBrokerが動作中の間のみ有効です。次回起動時にはUACの再確認が必要です。", "앱은 항상 시뮬레이션 모드로 시작합니다. 실제 권한은 이 창과 승인된 브로커가 실행 중일 때만 유효하며, 다시 시작할 때 UAC를 다시 확인해야 합니다.", "Aplikacja zawsze uruchamia się w trybie symulacji. Rzeczywiste uprawnienie obowiązuje tylko wtedy, gdy to okno i autoryzowany Broker są aktywne; przy kolejnym uruchomieniu trzeba ponownie potwierdzić UAC.", "O aplicativo sempre abre em Simulação. A autorização real vale somente enquanto esta janela e o Broker autorizado permanecerem ativos; ao abrir de novo, o UAC precisa ser confirmado novamente.", "Uygulama her zaman Simülasyon modunda açılır. Gerçek yetki yalnızca bu pencere ve yetkili Broker çalışırken geçerlidir; yeniden açıldığında UAC tekrar onaylanmalıdır.", "应用始终以模拟模式启动。实际授权仅在此窗口和已授权的 Broker 运行期间有效；下次打开时需要重新确认 UAC。", "應用程式一律以模擬模式啟動。實際授權僅在此視窗與已授權的 Broker 執行期間有效；下次開啟時需要重新確認 UAC。");
        Add("Pablo H. P. Silva · codinome Sable. Criação e desenvolvimento do projeto.", "Pablo H. P. Silva · přezdívka Sable. Autor a vývojář projektu.", "Pablo H. P. Silva · Codename Sable. Urheber und Entwickler des Projekts.", "Pablo H. P. Silva · alias Sable. Creador y desarrollador del proyecto.", "Pablo H. P. Silva · nom de code Sable. Créateur et développeur du projet.", "Pablo H. P. Silva · nome in codice Sable. Creatore e sviluppatore del progetto.", "Pablo H. P. Silva · コードネーム Sable。プロジェクトの制作者・開発者。", "Pablo H. P. Silva · 코드명 Sable. 프로젝트 제작자 및 개발자.", "Pablo H. P. Silva · pseudonim Sable. Twórca i deweloper projektu.", "Pablo H. P. Silva · codinome Sable. Criação e desenvolvimento do projeto.", "Pablo H. P. Silva · kod adı Sable. Projenin yaratıcısı ve geliştiricisi.", "Pablo H. P. Silva · 代号 Sable。项目创作者与开发者。", "Pablo H. P. Silva · 代號 Sable。專案創作者與開發者。");
        Add("Thalita Azevedo d M inspirou o nome e a homenagem do projeto.", "Thalita Azevedo d M inspirovala název a věnování projektu.", "Thalita Azevedo d M inspirierte den Namen und die Widmung des Projekts.", "Thalita Azevedo d M inspiró el nombre y el homenaje del proyecto.", "Thalita Azevedo d M a inspiré le nom et l’hommage du projet.", "Thalita Azevedo d M ha ispirato il nome e l’omaggio del progetto.", "Thalita Azevedo d M がプロジェクト名と献辞のインスピレーションです。", "Thalita Azevedo d M은 프로젝트 이름과 헌정의 영감이 되었습니다.", "Thalita Azevedo d M zainspirowała nazwę i dedykację projektu.", "Thalita Azevedo d M inspirou o nome e a homenagem do projeto.", "Thalita Azevedo d M, projenin adına ve ithafına ilham verdi.", "Thalita Azevedo d M 为项目名称和致敬内容带来了灵感。", "Thalita Azevedo d M 為專案名稱與致敬內容帶來靈感。");
        Add("O consultor e os relatórios são processados localmente. O aplicativo não envia automaticamente informações do computador para servidores.", "Konzultant a sestavy se zpracovávají místně. Aplikace automaticky neodesílá informace o počítači na servery.", "Berater und Berichte werden lokal verarbeitet. Die Anwendung sendet Computerinformationen nicht automatisch an Server.", "El asesor y los informes se procesan localmente. La aplicación no envía automáticamente información del equipo a servidores.", "Le conseiller et les rapports sont traités localement. L’application n’envoie pas automatiquement les informations de l’ordinateur à des serveurs.", "Il consulente e i report vengono elaborati localmente. L’applicazione non invia automaticamente informazioni del computer ai server.", "相談機能とレポートはローカルで処理されます。PC情報をサーバーへ自動送信しません。", "상담 기능과 보고서는 로컬에서 처리됩니다. 앱은 컴퓨터 정보를 서버로 자동 전송하지 않습니다.", "Konsultant i raporty są przetwarzane lokalnie. Aplikacja nie wysyła automatycznie informacji o komputerze na serwery.", "O consultor e os relatórios são processados localmente. O aplicativo não envia automaticamente informações do computador para servidores.", "Danışman ve raporlar yerel olarak işlenir. Uygulama bilgisayar bilgilerini sunuculara otomatik olarak göndermez.", "顾问和报告均在本地处理。应用不会自动将电脑信息发送到服务器。", "顧問與報告皆在本機處理。應用程式不會自動將電腦資訊傳送至伺服器。");
        Add("Última atividade", "Poslední aktivita", "Letzte Aktivität", "Última actividad", "Dernière activité", "Ultima attività", "最近の操作", "최근 활동", "Ostatnia aktywność", "Última atividade", "Son etkinlik", "最近活动", "最近活動");
        Add("autorizado nesta janela", "autorizováno v tomto okně", "in diesem Fenster autorisiert", "autorizado en esta ventana", "autorisé dans cette fenêtre", "autorizzato in questa finestra", "このウィンドウで許可", "이 창에서 승인됨", "autoryzowany w tym oknie", "autorizado nesta janela", "bu pencerede yetkili", "在此窗口授权", "在此視窗授權");
        Add("inativo; simulação não precisa dele", "neaktivní; simulace jej nepotřebuje", "inaktiv; für Simulation nicht erforderlich", "inactivo; la simulación no lo necesita", "inactif ; inutile en simulation", "inattivo; non serve in simulazione", "未使用。シミュレーションでは不要", "비활성 · 시뮬레이션에 필요 없음", "nieaktywny; symulacja go nie wymaga", "inativo; simulação não precisa dele", "etkin değil; simülasyonda gerekmez", "未启用；模拟模式不需要", "未啟用；模擬模式不需要");
        Add("sem resposta", "bez odezvy", "keine Antwort", "sin respuesta", "sans réponse", "nessuna risposta", "応答なし", "응답 없음", "brak odpowiedzi", "sem resposta", "yanıt yok", "无响应", "沒有回應");
        Add("Aplicação real", "Skutečné použití", "Echte Anwendung", "Aplicación real", "Application réelle", "Applicazione reale", "実適用", "실제 적용", "Rzeczywiste zastosowanie", "Aplicação real", "Gerçek uygulama", "实际应用", "實際套用");
        Add("Simulação: nenhuma alteração será aplicada.", "Simulace: nebudou provedeny žádné změny.", "Simulation: Es werden keine Änderungen vorgenommen.", "Simulación: no se aplicará ningún cambio.", "Simulation : aucune modification ne sera appliquée.", "Simulazione: non verrà applicata alcuna modifica.", "シミュレーション: 変更は適用されません。", "시뮬레이션: 변경 사항이 적용되지 않습니다.", "Symulacja: nie zostaną wprowadzone żadne zmiany.", "Simulação: nenhuma alteração será aplicada.", "Simülasyon: hiçbir değişiklik uygulanmaz.", "模拟：不会应用任何更改。", "模擬：不會套用任何變更。");
        Add("Ações reais usam somente comandos autorizados do Broker e pedem confirmação quando necessário.", "Skutečné akce používají pouze autorizované příkazy Brokeru a v případě potřeby vyžadují potvrzení.", "Reale Aktionen verwenden nur autorisierte Broker-Befehle und erfordern bei Bedarf eine Bestätigung.", "Las acciones reales solo usan comandos autorizados del Broker y solicitan confirmación cuando es necesario.", "Les actions réelles utilisent uniquement des commandes autorisées du Broker et demandent une confirmation si nécessaire.", "Le azioni reali usano solo comandi autorizzati del Broker e chiedono conferma quando necessario.", "実際の操作はBrokerの許可済みコマンドのみを使い、必要に応じて確認を求めます。", "실제 작업은 승인된 브로커 명령만 사용하며 필요한 경우 확인을 요청합니다.", "Rzeczywiste działania używają tylko autoryzowanych poleceń Brokera i w razie potrzeby wymagają potwierdzenia.", "Ações reais usam somente comandos autorizados do Broker e pedem confirmação quando necessário.", "Gerçek işlemler yalnızca Broker'ın yetkili komutlarını kullanır ve gerektiğinde onay ister.", "实际操作仅使用 Broker 授权的命令，并会在需要时请求确认。", "實際操作只會使用 Broker 授權的命令，並在需要時要求確認。");
        Add("Consulta o Defender, a proteção em tempo real e ameaças. Não inicia uma verificação de arquivos.", "Kontroluje Defender, ochranu v reálném čase a hrozby. Nespouští kontrolu souborů.", "Prüft Defender, Echtzeitschutz und Bedrohungen. Startet keinen Dateiscan.", "Consulta Defender, la protección en tiempo real y las amenazas. No inicia un análisis de archivos.", "Consulte Defender, la protection en temps réel et les menaces. Ne lance pas d’analyse de fichiers.", "Consulta Defender, protezione in tempo reale e minacce. Non avvia la scansione dei file.", "Defender、リアルタイム保護、脅威を確認します。ファイルスキャンは開始しません。", "Defender, 실시간 보호 및 위협을 확인합니다. 파일 검사를 시작하지 않습니다.", "Sprawdza Defendera, ochronę w czasie rzeczywistym i zagrożenia. Nie rozpoczyna skanowania plików.", "Consulta o Defender, a proteção em tempo real e ameaças. Não inicia uma verificação de arquivos.", "Defender'ı, gerçek zamanlı korumayı ve tehditleri denetler. Dosya taraması başlatmaz.", "查询 Defender、实时保护和威胁状态。不会启动文件扫描。", "查詢 Defender、即時保護與威脅狀態。不會啟動檔案掃描。");
        Add("Os dados de hardware são coletados localmente e exibidos apenas quando a leitura é confirmada.", "Údaje o hardwaru se shromažďují místně a zobrazí se pouze po potvrzení načtení.", "Hardwaredaten werden lokal erfasst und erst nach bestätigter Abfrage angezeigt.", "Los datos de hardware se recopilan localmente y solo se muestran cuando la lectura está confirmada.", "Les données matérielles sont collectées localement et affichées uniquement lorsque la lecture est confirmée.", "I dati hardware vengono raccolti localmente e mostrati solo quando la lettura è confermata.", "ハードウェア情報はローカルで収集され、読み取りが確認された場合のみ表示されます。", "하드웨어 데이터는 로컬에서 수집되며 읽기가 확인된 경우에만 표시됩니다.", "Dane sprzętowe są zbierane lokalnie i wyświetlane dopiero po potwierdzeniu odczytu.", "Os dados de hardware são coletados localmente e exibidos apenas quando a leitura é confirmada.", "Donanım verileri yerel olarak toplanır ve okuma doğrulandığında gösterilir.", "硬件数据在本地收集，并且仅在读取确认后显示。", "硬體資料會在本機收集，並只在確認讀取後顯示。");
        Add("Alternar tema", "Přepnout motiv", "Design wechseln", "Cambiar tema", "Changer de thème", "Cambia tema", "テーマを切り替え", "테마 전환", "Przełącz motyw", "Alternar tema", "Temayı değiştir", "切换主题", "切換佈景主題");
        Add("Abrir My Tali", "Otevřít My Tali", "My Tali öffnen", "Abrir My Tali", "Ouvrir My Tali", "Apri My Tali", "My Tali を開く", "My Tali 열기", "Otwórz My Tali", "Abrir My Tali", "My Tali'yi aç", "打开 My Tali", "開啟 My Tali");
        Add("Sair", "Ukončit", "Beenden", "Salir", "Quitter", "Esci", "終了", "종료", "Wyjdź", "Sair", "Çıkış", "退出", "結束");
        Add("Claro", "Světlý", "Hell", "Claro", "Clair", "Chiaro", "ライト", "밝게", "Jasny", "Claro", "Açık", "浅色", "淺色");
        Add("Escuro", "Tmavý", "Dunkel", "Oscuro", "Sombre", "Scuro", "ダーク", "어둡게", "Ciemny", "Escuro", "Koyu", "深色", "深色");
        Add("Automático", "Automatický", "Automatisch", "Automático", "Automatique", "Automatico", "自動", "자동", "Automatyczny", "Automático", "Otomatik", "自动", "自動");
        Add("Tema {0} ativo · clique para mudar para o tema {1}", "Motiv {0} je aktivní · kliknutím přepnete na motiv {1}", "Design {0} aktiv · klicken, um zu {1} zu wechseln", "Tema {0} activo · haga clic para cambiar al tema {1}", "Thème {0} actif · cliquez pour passer au thème {1}", "Tema {0} attivo · fai clic per passare al tema {1}", "テーマ {0} を使用中 · クリックして {1} に切り替え", "테마 {0} 사용 중 · 클릭하여 {1}(으)로 전환", "Motyw {0} aktywny · kliknij, aby przełączyć na {1}", "Tema {0} ativo · clique para mudar para o tema {1}", "{0} tema etkin · {1} temaya geçmek için tıklayın", "当前为{0}主题 · 点击切换到{1}主题", "目前為{0}佈景主題 · 按一下切換至{1}主題");
        Add("Criador e titular", "Autor a vlastník", "Urheber und Inhaber", "Creador y titular", "Créateur et titulaire", "Creatore e titolare", "制作者・権利者", "제작자 및 권리자", "Twórca i właściciel", "Criador e titular", "Yaratıcı ve hak sahibi", "创作者与所有者", "創作者與權利人");
        Add("Inspiração", "Inspirace", "Inspiration", "Inspiración", "Inspiration", "Ispirazione", "インスピレーション", "영감", "Inspiracja", "Inspiração", "İlham", "灵感来源", "靈感來源");
        Add("Homenagem · Provérbios 4:7", "Věnování · Přísloví 4:7", "Widmung · Sprüche 4,7", "Homenaje · Proverbios 4:7", "Hommage · Proverbes 4:7", "Omaggio · Proverbi 4:7", "献辞 · 箴言 4:7", "헌정 · 잠언 4:7", "Dedykacja · Przysłów 4:7", "Homenagem · Provérbios 4:7", "İthaf · Özdeyişler 4:7", "致敬 · 箴言 4:7", "致敬 · 箴言 4:7");
        Add("Versão {0} · aplicativo local para diagnóstico, desempenho e manutenção cuidadosa do Windows.", "Verze {0} · místní aplikace pro diagnostiku, výkon a šetrnou údržbu Windows.", "Version {0} · lokale Anwendung für Diagnose, Leistung und sorgfältige Windows-Wartung.", "Versión {0} · aplicación local para diagnóstico, rendimiento y mantenimiento cuidadoso de Windows.", "Version {0} · application locale de diagnostic, de performances et de maintenance prudente de Windows.", "Versione {0} · applicazione locale per diagnosi, prestazioni e manutenzione attenta di Windows.", "バージョン {0} · Windowsの診断、パフォーマンス、慎重なメンテナンスを行うローカルアプリです。", "버전 {0} · Windows 진단, 성능 및 신중한 유지 관리를 위한 로컬 앱입니다.", "Wersja {0} · lokalna aplikacja do diagnostyki, wydajności i ostrożnej konserwacji systemu Windows.", "Versão {0} · aplicativo local para diagnóstico, desempenho e manutenção cuidadosa do Windows.", "Sürüm {0} · Windows tanılama, performans ve dikkatli bakım için yerel uygulama.", "版本 {0} · 用于 Windows 诊断、性能和谨慎维护的本地应用。", "版本 {0} · 用於 Windows 診斷、效能與謹慎維護的本機應用程式。");

        return tables.ToDictionary(pair => pair.Key,
            pair => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(pair.Value, StringComparer.Ordinal));
    }
}
