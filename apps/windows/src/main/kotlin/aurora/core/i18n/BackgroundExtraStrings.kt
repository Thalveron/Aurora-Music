package aurora.core.i18n

import aurora.features.library.*

private val backgroundExtraKeys = listOf(
    "Choose a background image or video",
    "Could not set the wallpaper: ", "Could not set the video wallpaper: ",
    "Video wallpaper failed to load; album art is used instead",
    "Wallpaper failed to load; album art is used instead",
)

internal val backgroundExtraTextKeys: List<String> get() = backgroundExtraKeys

internal val backgroundExtraStrings: Map<Language, Map<String, String>> = mapOf(
    Language.CHINESE to listOf("选择背景图片或视频", "设置背景图失败：", "设置视频背景失败：", "视频背景加载失败，已回退到专辑封面", "背景图加载失败，已回退到专辑封面"),
    Language.TRADITIONAL_TW to listOf("選擇背景圖片或影片", "設定背景圖失敗：", "設定影片背景失敗：", "影片背景載入失敗，已改用專輯封面", "背景圖載入失敗，已改用專輯封面"),
    Language.TRADITIONAL_HK to listOf("選擇背景圖片或影片", "設定背景圖失敗：", "設定影片背景失敗：", "影片背景載入失敗，已改用專輯封面", "背景圖載入失敗，已改用專輯封面"),
    Language.ENGLISH to listOf("Choose a background image or video", "Could not set the wallpaper: ", "Could not set the video wallpaper: ", "Video wallpaper failed to load; album art is used instead", "Wallpaper failed to load; album art is used instead"),
    Language.GERMAN to listOf("Hintergrundbild oder -video auswählen", "Hintergrundbild konnte nicht gesetzt werden: ", "Videohintergrund konnte nicht gesetzt werden: ", "Videohintergrund konnte nicht geladen werden; Albumcover wird verwendet", "Hintergrundbild konnte nicht geladen werden; Albumcover wird verwendet"),
    Language.FRENCH to listOf("Choisir une image ou une vidéo d’arrière-plan", "Impossible de définir l’image d’arrière-plan : ", "Impossible de définir la vidéo d’arrière-plan : ", "La vidéo d’arrière-plan n’a pas pu être chargée ; la pochette est utilisée", "L’image d’arrière-plan n’a pas pu être chargée ; la pochette est utilisée"),
    Language.RUSSIAN to listOf("Выбрать фоновое изображение или видео", "Не удалось установить фон: ", "Не удалось установить видеофон: ", "Видеофон не загрузился; используется обложка альбома", "Фон не загрузился; используется обложка альбома"),
    Language.SPANISH to listOf("Elegir imagen o vídeo de fondo", "No se pudo establecer el fondo: ", "No se pudo establecer el vídeo de fondo: ", "El vídeo de fondo no se pudo cargar; se usa la portada", "El fondo no se pudo cargar; se usa la portada"),
    Language.PORTUGUESE_PT to listOf("Escolher imagem ou vídeo de fundo", "Não foi possível definir o fundo: ", "Não foi possível definir o vídeo de fundo: ", "O vídeo de fundo não carregou; é usada a capa", "O fundo não carregou; é usada a capa"),
    Language.PORTUGUESE_BR to listOf("Escolher imagem ou vídeo de fundo", "Não foi possível definir o plano de fundo: ", "Não foi possível definir o vídeo de fundo: ", "O vídeo de fundo não carregou; a capa é usada", "O plano de fundo não carregou; a capa é usada"),
    Language.JAPANESE to listOf("背景画像または動画を選択", "背景画像を設定できませんでした: ", "動画背景を設定できませんでした: ", "動画背景を読み込めませんでした。アルバムアートを使用します", "背景画像を読み込めませんでした。アルバムアートを使用します"),
    Language.KOREAN to listOf("배경 이미지 또는 동영상 선택", "배경 이미지를 설정할 수 없습니다: ", "동영상 배경을 설정할 수 없습니다: ", "동영상 배경을 불러오지 못해 앨범 아트를 사용합니다", "배경 이미지를 불러오지 못해 앨범 아트를 사용합니다"),
    Language.DUTCH to listOf("Achtergrondafbeelding of -video kiezen", "Kan achtergrondafbeelding niet instellen: ", "Kan videobachtergrond niet instellen: ", "Videobachtergrond laden mislukt; albumhoes wordt gebruikt", "Achtergrondafbeelding laden mislukt; albumhoes wordt gebruikt"),
    Language.ITALIAN to listOf("Scegli immagine o video di sfondo", "Impossibile impostare lo sfondo: ", "Impossibile impostare il video di sfondo: ", "Impossibile caricare il video di sfondo; viene usata la copertina", "Impossibile caricare lo sfondo; viene usata la copertina"),
    Language.POLISH to listOf("Wybierz obraz lub film tła", "Nie można ustawić tła: ", "Nie można ustawić tła wideo: ", "Nie udało się wczytać tła wideo; użyto okładki albumu", "Nie udało się wczytać tła; użyto okładki albumu"),
    Language.UKRAINIAN to listOf("Вибрати фонове зображення або відео", "Не вдалося встановити фон: ", "Не вдалося встановити відеофон: ", "Відеофон не завантажився; використовується обкладинка", "Фон не завантажився; використовується обкладинка"),
    Language.CZECH to listOf("Vybrat obrázek nebo video na pozadí", "Pozadí nelze nastavit: ", "Video na pozadí nelze nastavit: ", "Video na pozadí se nepodařilo načíst; použije se obal alba", "Pozadí se nepodařilo načíst; použije se obal alba"),
    Language.SWEDISH to listOf("Välj bakgrundsbild eller -video", "Det gick inte att ange bakgrund: ", "Det gick inte att ange videobakgrund: ", "Videobakgrunden kunde inte laddas; albumomslag används", "Bakgrunden kunde inte laddas; albumomslag används"),
    Language.HUNGARIAN to listOf("Háttérkép vagy videó kiválasztása", "Nem sikerült beállítani a hátteret: ", "Nem sikerült beállítani a videó hátteret: ", "A videó háttér betöltése nem sikerült; az album borítója lesz használva", "A háttér betöltése nem sikerült; az album borítója lesz használva"),
).mapValues { (_, rows) -> backgroundExtraKeys.zip(rows).toMap() }
