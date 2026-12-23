package aurora.core.i18n

import aurora.features.library.*

private val backgroundHintKeys = listOf(
    "Direct http(s) image or video links; mp4/webm/mov and similar are detected automatically",
    "Pick an image or video from this PC; copied to the user data folder, so the original may move",
    "Current: ", " (video)",
    "The classic theme paints a custom background flat (no blur, petals or aurora); solid colour when none is set",
)

internal val appearanceBackgroundHintTextKeys: List<String> get() = backgroundHintKeys

internal val appearanceBackgroundHintStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf(
        "支持图片和视频的 http/https 直链；视频自动识别 mp4/webm/mov 等扩展名",
        "从本机选择图片或视频；会复制到用户数据目录，原文件移动后仍有效",
        "当前：", "（视频）",
        "经典主题把自定义背景直接铺满（不做模糊、粒子或极光）；未设置背景时保持纯色",
    ),
    Language.TRADITIONAL_TW to listOf(
        "支援圖片和影片的 http/https 直連；影片自動辨識 mp4/webm/mov 等副檔名",
        "從本機選擇圖片或影片；會複製到使用者資料目錄，原始檔案移動後仍有效",
        "目前：", "（影片）",
        "經典主題將自訂背景直接鋪滿（不模糊、不顯示花瓣或極光）；未設定背景時保持純色",
    ),
    Language.TRADITIONAL_HK to listOf(
        "支援圖片及影片的 http/https 直連；影片自動辨識 mp4/webm/mov 等副檔名",
        "從本機選擇圖片或影片；會複製到使用者資料目錄，原始檔案移動後仍有效",
        "目前：", "（影片）",
        "經典主題將自訂背景直接鋪滿（不模糊、不顯示花瓣或極光）；未設定背景時保持純色",
    ),
    Language.ENGLISH to listOf(
        "Direct http(s) image or video links; mp4/webm/mov and similar are detected automatically",
        "Pick an image or video from this PC; copied to the user data folder, so the original may move",
        "Current: ", " (video)",
        "The classic theme paints a custom background flat (no blur, petals or aurora); solid colour when none is set",
    ),
    Language.GERMAN to listOf(
        "Direkte http(s)-Bild- oder Videolinks; mp4/webm/mov und ähnliche werden automatisch erkannt",
        "Bild oder Video von diesem PC wählen; wird in den Benutzerdatenordner kopiert, das Original darf verschoben werden",
        "Aktuell: ", " (Video)",
        "Das klassische Theme zeichnet einen eigenen Hintergrund flach (keine Unschärfe, Blüten oder Aurora); einfarbig, wenn keiner gesetzt ist",
    ),
    Language.FRENCH to listOf(
        "Liens http(s) directs vers une image ou une vidéo ; mp4/webm/mov et formats similaires sont détectés automatiquement",
        "Choisir une image ou une vidéo sur ce PC ; copiée dans le dossier des données utilisateur, l’original peut être déplacé",
        "Actuel : ", " (vidéo)",
        "Le thème classique affiche un arrière-plan personnalisé à plat (sans flou, pétales ni aurore) ; couleur unie si aucun n’est défini",
    ),
    Language.RUSSIAN to listOf(
        "Прямые http(s)-ссылки на изображения или видео; mp4/webm/mov и подобные определяются автоматически",
        "Выберите изображение или видео на этом ПК; файл копируется в папку данных пользователя, оригинал можно перемещать",
        "Сейчас: ", " (видео)",
        "Классическая тема рисует пользовательский фон без размытия, лепестков и полярного сияния; сплошной цвет, если фон не задан",
    ),
    Language.SPANISH to listOf(
        "Enlaces http(s) directos a imágenes o vídeos; mp4/webm/mov y similares se detectan automáticamente",
        "Elige una imagen o vídeo de este PC; se copia a la carpeta de datos del usuario, así que el original puede moverse",
        "Actual: ", " (vídeo)",
        "El tema clásico pinta un fondo personalizado plano (sin desenfoque, pétalos ni aurora); color sólido si no hay fondo",
    ),
    Language.PORTUGUESE_PT to listOf(
        "Ligações http(s) diretas para imagens ou vídeos; mp4/webm/mov e semelhantes são detetados automaticamente",
        "Escolha uma imagem ou vídeo deste PC; é copiado para a pasta de dados do utilizador, pelo que o original pode ser movido",
        "Atual: ", " (vídeo)",
        "O tema clássico desenha um fundo personalizado plano (sem desfoque, pétalas ou aurora); cor sólida quando não existe fundo",
    ),
    Language.PORTUGUESE_BR to listOf(
        "Links http(s) diretos para imagens ou vídeos; mp4/webm/mov e similares são detectados automaticamente",
        "Escolha uma imagem ou vídeo deste PC; é copiado para a pasta de dados do usuário, então o original pode ser movido",
        "Atual: ", " (vídeo)",
        "O tema clássico desenha um plano de fundo personalizado sem desfoque, pétalas ou aurora; cor sólida quando nenhum é definido",
    ),
    Language.JAPANESE to listOf(
        "画像または動画の http(s) 直リンクに対応。mp4/webm/mov などは自動認識されます",
        "この PC から画像または動画を選択。ユーザーデータフォルダーにコピーされるため、元ファイルを移動しても有効です",
        "現在: ", "（動画）",
        "クラシックテーマではカスタム背景をぼかし・花びら・オーロラなしで平坦に表示します。未設定時は単色です",
    ),
    Language.KOREAN to listOf(
        "이미지 또는 동영상의 http(s) 직접 링크를 지원하며 mp4/webm/mov 등은 자동으로 감지합니다",
        "이 PC에서 이미지나 동영상을 선택하세요. 사용자 데이터 폴더로 복사되므로 원본을 이동해도 유지됩니다",
        "현재: ", " (동영상)",
        "클래식 테마는 사용자 배경을 흐림, 꽃잎, 오로라 없이 평면으로 표시합니다. 배경이 없으면 단색입니다",
    ),
    Language.DUTCH to listOf(
        "Directe http(s)-links naar afbeeldingen of video's; mp4/webm/mov en vergelijkbaar worden automatisch herkend",
        "Kies een afbeelding of video van deze pc; wordt naar de gebruikersgegevensmap gekopieerd, het origineel mag verplaatsen",
        "Huidig: ", " (video)",
        "Het klassieke thema tekent een eigen achtergrond vlak (geen vervaging, bloemblaadjes of aurora); effen kleur als er geen is ingesteld",
    ),
    Language.ITALIAN to listOf(
        "Link http(s) diretti a immagini o video; mp4/webm/mov e simili vengono rilevati automaticamente",
        "Scegli un'immagine o un video da questo PC; viene copiato nella cartella dati utente, quindi l'originale può essere spostato",
        "Attuale: ", " (video)",
        "Il tema classico disegna uno sfondo personalizzato piatto (senza sfocatura, petali o aurora); colore pieno se non impostato",
    ),
    Language.POLISH to listOf(
        "Bezpośrednie linki http(s) do obrazów lub filmów; mp4/webm/mov i podobne są wykrywane automatycznie",
        "Wybierz obraz lub film z tego komputera; zostanie skopiowany do folderu danych użytkownika, więc oryginał można przenieść",
        "Bieżące: ", " (film)",
        "Motyw klasyczny rysuje własne tło płasko (bez rozmycia, płatków ani zorzy); jednolity kolor, gdy tło nie jest ustawione",
    ),
    Language.UKRAINIAN to listOf(
        "Прямі http(s)-посилання на зображення чи відео; mp4/webm/mov та подібні визначаються автоматично",
        "Виберіть зображення чи відео на цьому ПК; копіюється в папку даних користувача, оригінал можна переміщати",
        "Зараз: ", " (відео)",
        "Класична тема малює власний фон пласко (без розмиття, пелюсток чи полярного сяйва); суцільний колір, якщо фон не задано",
    ),
    Language.CZECH to listOf(
        "Přímé odkazy http(s) na obrázky nebo videa; mp4/webm/mov a podobné se rozpoznají automaticky",
        "Vyberte obrázek nebo video z tohoto PC; zkopíruje se do složky uživatelských dat, takže původní soubor lze přesunout",
        "Aktuální: ", " (video)",
        "Klasický motiv kreslí vlastní pozadí ploše (bez rozostření, okvětních lístků či polární záře); jednolitá barva, pokud není nastaveno",
    ),
    Language.SWEDISH to listOf(
        "Direkta http(s)-länkar till bilder eller videor; mp4/webm/mov och liknande identifieras automatiskt",
        "Välj en bild eller video från den här datorn; kopieras till användarens datamapp, så originalet kan flyttas",
        "Aktuell: ", " (video)",
        "Det klassiska temat ritar en egen bakgrund platt (ingen oskärpa, kronblad eller aurora); enfärgat när ingen är inställd",
    ),
    Language.HUNGARIAN to listOf(
        "Közvetlen http(s) kép- vagy videóhivatkozások; az mp4/webm/mov és hasonlók automatikusan felismerhetők",
        "Válassz képet vagy videót erről a PC-ről; a felhasználói adatmappába másolódik, így az eredeti áthelyezhető",
        "Jelenlegi: ", " (videó)",
        "A klasszikus téma a saját hátteret laposan rajzolja (elmosás, szirmok és auróra nélkül); tömör szín, ha nincs beállítva háttér",
    ),
).mapValues { (_, rows) -> backgroundHintKeys.zip(rows).toMap() }
