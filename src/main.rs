#![windows_subsystem = "windows"]

use eframe::egui;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::mpsc::{self, Receiver, Sender};
use std::thread;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

const APP_VERSION: &str = "2.2";
const AD_CONFIG_URL: &str = "https://github.com/ipsoyob/blitz-voice-packs/raw/refs/heads/main/ad.json";
const STATS_BANNER_BYTES: &[u8] = include_bytes!("../assets/stats_tank.png");
const PROMO_BANNER_BYTES: &[u8] = include_bytes!("../assets/promo_collab.png");
const MANIFEST_URL: &str = "https://github.com/ipsoyob/blitz-voice-packs/raw/refs/heads/main/packs.json";
const VERSION_URL: &str = "https://github.com/ipsoyob/blitz-voice-packs/raw/refs/heads/main/app_version.json";
const APP_ICON_BYTES: &[u8] = include_bytes!("../assets/app.ico");
const STOCK_RU_BYTES: &[u8] = include_bytes!("../assets/ru/voiceover_crew.bnk.dvpl");
const STOCK_RU_OLD_BYTES: &[u8] = include_bytes!("../assets/common/ru_old/voiceover_crew.bnk.dvpl");
const STOCK_EU_RU_BYTES: &[u8] = include_bytes!("../assets/eu/ru/voiceover_crew.bnk.dvpl");
const STOCK_EU_EN_BYTES: &[u8] = include_bytes!("../assets/eu/en/voiceover_crew.bnk.dvpl");
const RU_ICON_BYTES: &[u8] = include_bytes!("../assets/ru_icon.png");
const EU_ICON_BYTES: &[u8] = include_bytes!("../assets/eu_icon.png");


#[derive(Serialize, Deserialize, Clone, Default)]
#[serde(rename_all = "PascalCase")]
struct AppConfig {
    #[serde(default = "default_region")]
    region: String,
    #[serde(default)]
    game_data_path: String,
    #[serde(default)]
    game_data_path_eu: String,
    #[serde(default)]
    active_profile: String,
    #[serde(default)]
    favorites: Vec<String>,
    #[serde(default = "default_accent")]
    accent_color: String,
    #[serde(default)]
    is_light_theme: bool,
}

fn default_region() -> String {
    "RU".to_string()
}

fn default_accent() -> String {
    "#FF8C00".to_string()
}

#[derive(Deserialize, Clone, Debug)]
struct RemotePackInfo {
    #[serde(default)]
    name: String,
    #[serde(default)]
    url: String,
    #[serde(default, alias = "previewUrl", alias = "preview")]
    preview_url: String,
    #[serde(default)]
    source: String,
    #[serde(default, alias = "pageUrl", alias = "page")]
    page_url: String,
}


#[derive(Deserialize, Clone, Debug)]
struct RemoteAppVersion {
    #[serde(default)]
    version: String,
    #[serde(default)]
    exe_url: String,
}

#[derive(Deserialize, Clone, Debug)]
struct PromoBannerData {
    #[serde(default = "default_true")]
    enabled: bool,
    #[serde(default = "default_promo_badge")]
    badge: String,
    #[serde(default = "default_promo_title")]
    title: String,
    #[serde(default = "default_promo_btn")]
    btn_text: String,
    #[serde(default = "default_tg_url")]
    url: String,
    #[serde(default)]
    image_url: String,
    #[serde(default = "default_promo_hex")]
    accent_hex: String,
}

#[derive(Deserialize, Clone, Debug)]
struct RemoteAdConfig {
    #[serde(default = "default_downloads")]
    downloads_count: String,
    #[serde(default = "default_ssd_pct")]
    ssd_percent: u8,
    #[serde(default = "default_tg_url")]
    reviews_url: String,
    #[serde(default)]
    promo: PromoBannerData,
}

fn default_true() -> bool { true }
fn default_promo_badge() -> String { "НА ЗАКАЗ".to_string() }
fn default_promo_title() -> String { "Заказать свой\nпак озвучки от 200 ₽".to_string() }
fn default_promo_btn() -> String { "Перейти →".to_string() }
fn default_tg_url() -> String { "https://t.me/putin_blitz".to_string() }
fn default_promo_hex() -> String { "#8B5CF6".to_string() }
fn default_downloads() -> String { "0".to_string() }
fn default_ssd_pct() -> u8 { 0 }

impl Default for PromoBannerData {
    fn default() -> Self {
        Self {
            enabled: true,
            badge: default_promo_badge(),
            title: default_promo_title(),
            btn_text: default_promo_btn(),
            url: default_tg_url(),
            image_url: String::new(),
            accent_hex: default_promo_hex(),
        }
    }
}

impl Default for RemoteAdConfig {
    fn default() -> Self {
        Self {
            downloads_count: default_downloads(),
            ssd_percent: default_ssd_pct(),
            reviews_url: default_tg_url(),
            promo: PromoBannerData::default(),
        }
    }
}

#[derive(Clone, Debug)]
struct VoiceProfileItem {
    name: String,
    folder_path: PathBuf,
    download_url: String,
    page_url: String,
    preview_url: String,
    is_downloaded: bool,
    is_official: bool,
    is_for_blitz: bool,
    sha256: String,
}

enum BgEvent {
    PacksLoaded(Result<Vec<RemotePackInfo>, String>),
    VersionChecked(Option<RemoteAppVersion>),
    DownloadProgress(f32),
    PreviewLoaded(Result<(String, PathBuf), String>),
    InstallFinished(Result<String, String>),
    UpdateFinished(Result<PathBuf, String>),
    AdConfigLoaded(RemoteAdConfig),
    PromoImageLoaded(Vec<u8>),
    SsdPercentLoaded(u8),
}

struct BlitzVoiceApp {
    base_dir: PathBuf,
    profiles_root: PathBuf,
    official_dir: PathBuf,
    forblitz_dir: PathBuf,
    custom_dir: PathBuf,
    config_path: PathBuf,
    config: AppConfig,
    remote_packs: Vec<RemotePackInfo>,
    profiles: Vec<VoiceProfileItem>,
    selected_name: Option<String>,
    active_tab: usize,
    search_query: String,
    status_text: String,
    is_status_error: bool,
    is_busy: bool,
    download_progress: Option<f32>,
    update_info: Option<RemoteAppVersion>,
    show_palette: bool,
    show_rgb_modal: bool,
    rgb_r: String,
    rgb_g: String,
    rgb_b: String,
    show_help: bool,
    tx: Sender<BgEvent>,
    rx: Receiver<BgEvent>,
    playing_name: Option<String>,
    audio_stream: Option<(rodio::OutputStream, rodio::OutputStreamHandle)>,
    audio_sink: Option<rodio::Sink>,
    ad_config: RemoteAdConfig,
    play_started_at: Option<Instant>,
    play_duration: Duration,
    stats_tex: Option<egui::TextureHandle>,
    promo_tex: Option<egui::TextureHandle>,
    ru_icon_tex: Option<egui::TextureHandle>,
    eu_icon_tex: Option<egui::TextureHandle>,
    scroll_to_selected: bool,
    roulette_ticks_left: usize,
    roulette_next_tick: Option<Instant>,
    roulette_delay_ms: u64,
}
impl BlitzVoiceApp {
    fn new(cc: &eframe::CreationContext<'_>) -> Self {
        let exe_path = std::env::current_exe().unwrap_or_else(|_| PathBuf::from("."));
        let base_dir = exe_path.parent().unwrap_or_else(|| Path::new(".")).to_path_buf();
        let profiles_root = base_dir.join("Profiles");
        let official_dir = profiles_root.join("Official");
        let forblitz_dir = profiles_root.join("ForBlitz");
        let custom_dir = profiles_root.join("Custom");
        let _ = fs::create_dir_all(&custom_dir);
        let _ = fs::remove_file(base_dir.join("BlitzVoiceManager.old.exe"));
        let _ = fs::create_dir_all(profiles_root.join("_Previews"));
        let _ = fs::create_dir_all(&official_dir);
        let _ = fs::create_dir_all(&forblitz_dir);
        let _ = fs::create_dir_all(&custom_dir);
        let stats_tex = load_texture_from_bytes(&cc.egui_ctx, "stats_banner", STATS_BANNER_BYTES);
        let promo_tex = load_texture_from_bytes(&cc.egui_ctx, "promo_banner", PROMO_BANNER_BYTES);
        let ru_icon_tex = load_texture_from_bytes(&cc.egui_ctx, "ru_icon", RU_ICON_BYTES);
        let eu_icon_tex = load_texture_from_bytes(&cc.egui_ctx, "eu_icon", EU_ICON_BYTES);
        let config_path = base_dir.join("config.json");
        
        let mut config: AppConfig = fs::read_to_string(&config_path)
            .ok()
            .and_then(|s| serde_json::from_str(&s).ok())
            .unwrap_or_default();
        if config.accent_color.is_empty() {
            config.accent_color = default_accent();
        }
        
        if config.region != "EU" {
            config.region = "RU".to_string();
        }

        let looks_like_eu = |p: &str| -> bool {
            let s = p.to_lowercase();
            s.contains("wot blitz") || s.contains("wotblitz") || s.contains("world of tanks blitz") || s.contains("wargaming")
        };

        if !config.game_data_path.is_empty() && looks_like_eu(&config.game_data_path) {
            if config.game_data_path_eu.is_empty() {
                config.game_data_path_eu = config.game_data_path.clone();
            }
            config.game_data_path.clear();
        }

        if !config.game_data_path_eu.is_empty() && !looks_like_eu(&config.game_data_path_eu) {
            if config.game_data_path.is_empty() {
                config.game_data_path = config.game_data_path_eu.clone();
            }
            config.game_data_path_eu.clear();
        }

        if config.game_data_path.is_empty() || !Path::new(&config.game_data_path).exists() {
            config.game_data_path = auto_detect_game_path_by_region(false).unwrap_or_default();
        }
        if config.game_data_path_eu.is_empty() || !Path::new(&config.game_data_path_eu).exists() {
            config.game_data_path_eu = auto_detect_game_path_by_region(true).unwrap_or_default();
        }

        let (tx, rx) = mpsc::channel();
        let mut app = Self {
            base_dir,
            profiles_root,
            official_dir,
            forblitz_dir,
            custom_dir,
            config_path,
            config,
            remote_packs: Vec::new(),
            profiles: Vec::new(),
            selected_name: None,
            active_tab: 0,
            search_query: String::new(),
            status_text: "Готов к работе. Выбери озвучку из списка слева.".to_string(),
            is_status_error: false,
            is_busy: false,
            download_progress: None,
            update_info: None,
            show_palette: false,
            show_rgb_modal: false,
            rgb_r: "255".to_string(),
            rgb_g: "140".to_string(),
            rgb_b: "0".to_string(),
            show_help: false,
            tx,
            rx,
            playing_name: None,
            audio_stream: None,
            audio_sink: None,
            ad_config: RemoteAdConfig::default(),
            play_started_at: None,
            play_duration: Duration::from_secs(7),
            stats_tex,
            promo_tex,
            ru_icon_tex,
            eu_icon_tex,
            scroll_to_selected: false,
            roulette_ticks_left: 0,
            roulette_next_tick: None,
            roulette_delay_ms: 45,

        };
        app.save_config();
        if let Ok(cached_json) = fs::read_to_string(app.profiles_root.join("packs_cache.json")) {
            if let Ok(list) = serde_json::from_str::<Vec<RemotePackInfo>>(&cached_json) {
                app.remote_packs = list;
            }
        }
        app.rebuild_profiles();
        app.fetch_remote_data();
        unsafe {
            let h = windows_sys::Win32::System::Threading::GetCurrentProcess();
            windows_sys::Win32::System::Threading::SetProcessWorkingSetSize(h, usize::MAX, usize::MAX);
        }
        app
    }
    fn is_eu(&self) -> bool {
        self.config.region == "EU"
    }

    fn current_game_path(&self) -> &str {
        if self.is_eu() {
            &self.config.game_data_path_eu
        } else {
            &self.config.game_data_path
        }
    }

    fn set_current_game_path(&mut self, path: String) {
        if self.is_eu() {
            self.config.game_data_path_eu = path;
        } else {
            self.config.game_data_path = path;
        }
    }


    fn save_config(&self) {
        if let Ok(json) = serde_json::to_string_pretty(&self.config) {
            let _ = fs::write(&self.config_path, json);
        }
    }

    fn fetch_remote_data(&self) {
        
        let tx1 = self.tx.clone();
        let cache_path = self.profiles_root.join("packs_cache.json");
        thread::spawn(move || {
            let ts = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs();
            let url = format!("{}?t={}", MANIFEST_URL, ts);
            let res: Result<Vec<RemotePackInfo>, String> = (|| {
                let txt = reqwest::blocking::get(&url)
                    .and_then(|r| r.error_for_status())
                    .map_err(|e| e.to_string())?
                    .text()
                    .map_err(|e| e.to_string())?;
                let list: Vec<RemotePackInfo> = serde_json::from_str(&txt).map_err(|e| e.to_string())?;
                let _ = fs::write(&cache_path, &txt);
                Ok(list)
            })();
            let _ = tx1.send(BgEvent::PacksLoaded(res));
        });

        let tx2 = self.tx.clone();
        thread::spawn(move || {
            let ts = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs();
            let url = format!("{}?t={}", VERSION_URL, ts);
            let info = reqwest::blocking::get(&url)
                .ok()
                .and_then(|r| r.json::<RemoteAppVersion>().ok())
                .filter(|v| is_newer_version(&v.version, APP_VERSION));
            let _ = tx2.send(BgEvent::VersionChecked(info));
        });

        let tx3 = self.tx.clone();
        thread::spawn(move || {
            let ts = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs();
            let url = format!("{}?t={}", AD_CONFIG_URL, ts);
            if let Ok(resp) = reqwest::blocking::get(&url) {
                if let Ok(ad) = resp.json::<RemoteAdConfig>() {
                    let img_url = ad.promo.image_url.trim().to_string();
                    let _ = tx3.send(BgEvent::AdConfigLoaded(ad));
                    if !img_url.is_empty() {
                        if let Ok(img_resp) = reqwest::blocking::get(&img_url) {
                            if let Ok(bytes) = img_resp.bytes() {
                                let _ = tx3.send(BgEvent::PromoImageLoaded(bytes.to_vec()));
                            }
                        }
                    }
                }
            }
        });

        let tx4 = self.tx.clone();
        thread::spawn(move || {
            if let Ok(resp) = reqwest::blocking::Client::builder()
                .user_agent("Mozilla/5.0 (Windows NT 10.0; Win64; x64)")
                .build()
                .and_then(|c| c.get("https://yoomoney.ru/fundraise/1MC7V66STTN.261224").send())
            {
                if let Ok(body) = resp.text() {
                    if let Some(pct) = parse_yoomoney_percent(&body) {
                        let _ = tx4.send(BgEvent::SsdPercentLoaded(pct));
                    }
                }
            }
        });



    }

    fn rebuild_profiles(&mut self) {
        let mut list = Vec::new();
        let mut added = HashSet::new();
        let mut remote_map: HashMap<String, RemotePackInfo> = HashMap::new();
        for rp in &self.remote_packs {
            let safe = sanitize_filename(&rp.name);
            if !safe.is_empty() {
                remote_map.entry(safe.to_lowercase()).or_insert_with(|| rp.clone());
            }
        }
        let scan_dirs = [
            (&self.official_dir, true, false),
            (&self.forblitz_dir, true, true),
            (&self.custom_dir, false, false),
        ];
        for (root, is_off, is_fb) in scan_dirs {
            if let Ok(entries) = fs::read_dir(root) {
                for entry in entries.flatten() {
                    let path = entry.path();
                    if !path.is_dir() {
                        continue;
                    }
                    if let Some(dvpl) = find_dvpl_in_dir(&path) {
                        let name = path.file_name().unwrap_or_default().to_string_lossy().to_string();
                        let matched = remote_map.get(&name.to_lowercase());
                        list.push(VoiceProfileItem {
                            name: name.clone(),
                            folder_path: path,
                            download_url: matched.map(|m| m.url.clone()).unwrap_or_default(),
                            page_url: matched.map(|m| m.page_url.clone()).unwrap_or_default(),
                            preview_url: matched.map(|m| m.preview_url.clone()).unwrap_or_default(),
                            is_downloaded: true,
                            is_official: is_off,
                            is_for_blitz: is_fb,
                            sha256: compute_sha256(&dvpl),
                        });
                        added.insert(name.to_lowercase());
                    }
                }
            }
        }
        for rp in &self.remote_packs {
            let safe = sanitize_filename(&rp.name);
            if safe.is_empty() || rp.url.trim().is_empty() || added.contains(&safe.to_lowercase()) {
                continue;
            }
            let is_fb = rp.source.trim().eq_ignore_ascii_case("forblitz");
            let target = if is_fb {
                self.forblitz_dir.join(&safe)
            } else {
                self.official_dir.join(&safe)
            };
            list.push(VoiceProfileItem {
                name: safe.clone(),
                folder_path: target,
                download_url: rp.url.trim().to_string(),
                page_url: rp.page_url.trim().to_string(),
                preview_url: rp.preview_url.trim().to_string(),
                is_downloaded: false,
                is_official: true,
                is_for_blitz: is_fb,
                sha256: String::new(),
            });
            added.insert(safe.to_lowercase());
        }
        let favs = &self.config.favorites;
        list.sort_by(|a, b| {
            let fa = favs.iter().any(|f| f.eq_ignore_ascii_case(&a.name));
            let fb = favs.iter().any(|f| f.eq_ignore_ascii_case(&b.name));
            fb.cmp(&fa)
                .then_with(|| b.is_downloaded.cmp(&a.is_downloaded))
                .then_with(|| a.name.to_lowercase().cmp(&b.name.to_lowercase()))
        });
                let cur_path = self.current_game_path().to_string();
        if !cur_path.is_empty() {
            let wwise = Path::new(&cur_path).join("WwiseSound");
            let game_files = [
                wwise.join("common").join("ru").join("voiceover_crew.bnk.dvpl"),
                wwise.join("ru").join("voiceover_crew.bnk.dvpl"),
                wwise.join("common").join("en").join("voiceover_crew.bnk.dvpl"),
                wwise.join("en").join("voiceover_crew.bnk.dvpl"),
                wwise.join("common").join("ru_old").join("voiceover_crew.bnk.dvpl"),
            ];
            if let Some(active_file) = game_files.iter().find(|p| p.exists()) {
                let game_hash = compute_sha256(active_file);
                if game_hash == hash_bytes(STOCK_RU_BYTES)
                || game_hash == hash_bytes(STOCK_RU_OLD_BYTES)
                || game_hash == hash_bytes(STOCK_EU_RU_BYTES)
                || game_hash == hash_bytes(STOCK_EU_EN_BYTES)
                {

                    self.config.active_profile = "Оригинальная озвучка".to_string();
                } else if let Some(found) = list.iter().find(|p| !p.sha256.is_empty() && p.sha256 == game_hash) {
                    self.config.active_profile = found.name.clone();
                } else {
                    self.config.active_profile = "Неизвестная (сторонний мод)".to_string();
                }
            } else {
                self.config.active_profile = "Оригинальная озвучка".to_string();
            }
        } else {
            self.config.active_profile = String::new();
        }
        self.profiles = list;
    }

    fn install_profile(&mut self, item: VoiceProfileItem, ctx: egui::Context) {
        let cur_path = self.current_game_path().to_string();
        if cur_path.is_empty() || !Path::new(&cur_path).join("WwiseSound").exists() {
            self.set_status(&format!("Сначала укажи папку Data {} через кнопку «Обзор...»!", self.config.region), true);
            return;
        }
        self.is_busy = true;
        self.download_progress = Some(0.0);
        self.set_status(&format!("Устанавливаю «{}» ({})...", item.name, self.config.region), false);
        let tx = self.tx.clone();
        let game_data = PathBuf::from(&cur_path);
        thread::spawn(move || {
            let res = (|| -> Result<String, String> {
                let dest_dvpl = item.folder_path.join("voiceover_crew.bnk.dvpl");
                if !dest_dvpl.exists() {
                    if item.download_url.is_empty() {
                        return Err("Нет ссылки для скачивания мода".to_string());
                    }
                    let bytes = download_with_progress(&item.download_url, &tx, &ctx)?;
                    fs::create_dir_all(&item.folder_path).map_err(|e| e.to_string())?;
                    fs::write(&dest_dvpl, &bytes).map_err(|e| e.to_string())?;
                }

                let wwise = game_data.join("WwiseSound");
                let targets = [
                    wwise.join("ru").join("voiceover_crew.bnk.dvpl"),
                    wwise.join("common").join("ru").join("voiceover_crew.bnk.dvpl"),
                    wwise.join("common").join("ru_old").join("voiceover_crew.bnk.dvpl"),
                    wwise.join("en").join("voiceover_crew.bnk.dvpl"),
                    wwise.join("common").join("en").join("voiceover_crew.bnk.dvpl"),
                ];
                let mut copied = 0;
                for dst in &targets {
                    if let Some(parent) = dst.parent() {
                        if parent.exists() {
                            fs::copy(&dest_dvpl, dst).map_err(|e| format!("Закрой игру перед установкой! ({})", e))?;
                            copied += 1;
                        }
                    }
                }
                if copied == 0 {
                    return Err("Не найдены папки ru / en в WwiseSound!".to_string());
                }
                Ok(item.name)
            })();
            let _ = tx.send(BgEvent::InstallFinished(res));
        });
    }   

    fn restore_stock(&mut self) {
        let cur_path = self.current_game_path().to_string();
        if cur_path.is_empty() || !Path::new(&cur_path).join("WwiseSound").exists() {
            self.set_status("Сначала укажи папку Data игры!", true);
            return;
        }
        let wwise = Path::new(&cur_path).join("WwiseSound");
        let pairs: Vec<(PathBuf, &[u8])> = if self.is_eu() {
            vec![
                (wwise.join("ru").join("voiceover_crew.bnk.dvpl"), STOCK_EU_RU_BYTES),
                (wwise.join("common").join("ru").join("voiceover_crew.bnk.dvpl"), STOCK_EU_RU_BYTES),
                (wwise.join("en").join("voiceover_crew.bnk.dvpl"), STOCK_EU_EN_BYTES),
                (wwise.join("common").join("en").join("voiceover_crew.bnk.dvpl"), STOCK_EU_EN_BYTES),
            ]
        } else {
            vec![
                (wwise.join("ru").join("voiceover_crew.bnk.dvpl"), STOCK_RU_BYTES),
                (wwise.join("common").join("ru").join("voiceover_crew.bnk.dvpl"), STOCK_RU_BYTES),
                (wwise.join("common").join("ru_old").join("voiceover_crew.bnk.dvpl"), STOCK_RU_OLD_BYTES),
                (wwise.join("en").join("voiceover_crew.bnk.dvpl"), STOCK_RU_BYTES),
                (wwise.join("common").join("en").join("voiceover_crew.bnk.dvpl"), STOCK_RU_BYTES),
            ]
        };
        let mut ok_count = 0;
        for (dst, data) in &pairs {
            if let Some(parent) = dst.parent() {
                if parent.exists() && fs::write(dst, data).is_ok() {
                    ok_count += 1;
                }
            }
        }
        if ok_count > 0 {
            self.config.active_profile = "Оригинальная озвучка".to_string();
            self.save_config();
            self.set_status(&format!("Оригинальная озвучка ({}) успешно восстановлена!", self.config.region), false);
        } else {
            self.set_status("Ошибка записи в WwiseSound (закрой игру перед откатом)", true);
        }
    }


    fn import_custom_mod(&mut self) {
        if let Some(file) = rfd::FileDialog::new()
            .add_filter("Озвучка Tanks Blitz", &["dvpl"])
            .pick_file()
        {
            let stem = file
                .file_stem()
                .unwrap_or_default()
                .to_string_lossy()
                .replace("voiceover_crew.bnk", "")
                .trim()
                .to_string();
            let mod_name = if stem.is_empty() {
                format!(
                    "Мой мод {}",
                    SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().as_secs() % 10000
                )
            } else {
                sanitize_filename(&stem)
            };
            let target_dir = self.custom_dir.join(&mod_name);
            if fs::create_dir_all(&target_dir).is_ok()
                && fs::copy(&file, target_dir.join("voiceover_crew.bnk.dvpl")).is_ok()
            {
                self.rebuild_profiles();
                self.selected_name = Some(mod_name.clone());
                self.active_tab = 0;
                self.set_status(&format!("Свой мод «{}» добавлен!", mod_name), false);
            }
        }
    }

    fn launch_game(&mut self) {
        let cur_path = self.current_game_path().to_string();
        if cur_path.is_empty() {
            self.set_status("Сначала укажи папку Data игры!", true);
            return;
        }
        let data_path = Path::new(&cur_path);
        if let Some(game_root) = data_path.parent() {
            for exe_name in ["TanksBlitz.exe", "wotblitz.exe"] {
                let candidate = game_root.join(exe_name);
                if candidate.exists() && std::process::Command::new(&candidate).spawn().is_ok() {
                    self.set_status(&format!("Запускаю {}...", exe_name), false);
                    return;
                }
            }
        }
        self.set_status("Не удалось найти exe игры рядом с папкой Data", true);
    }


    fn toggle_preview(&mut self, item: &VoiceProfileItem, ctx: egui::Context) {
        if let Some(sink) = self.audio_sink.take() {
            sink.stop();
        }

        if self.playing_name.as_deref() == Some(&item.name) {
            self.playing_name = None;
            self.set_status("Предпрослушка остановлена.", false);
            return;
        }
        self.playing_name = None;

        if item.preview_url.is_empty() {
            self.set_status("Для этой озвучки пока нет аудио-примера.", true);
            return;
        }

        let previews_dir = self.profiles_root.join("_Previews");
        let safe_name = sanitize_filename(&item.name);
        let cache_file = previews_dir.join(format!("{}.audio", safe_name));

        if cache_file.exists() {
            self.play_cached_audio(&item.name, &cache_file);
            return;
        }

        self.is_busy = true;
        self.download_progress = Some(0.0);
        self.set_status(&format!("Загружаю пример «{}»...", item.name), false);

        let tx = self.tx.clone();
        let url = item.preview_url.clone();
        let name = item.name.clone();
        thread::spawn(move || {
            let res = (|| -> Result<(String, PathBuf), String> {
                let bytes = download_with_progress(&url, &tx, &ctx)?;
                if bytes.len() < 512 {
                    return Err("Файл примера пустой.".to_string());
                }
                fs::write(&cache_file, &bytes).map_err(|e| e.to_string())?;
                Ok((name, cache_file))
            })();
            let _ = tx.send(BgEvent::PreviewLoaded(res));
            ctx.request_repaint();
        });
    }

    fn play_cached_audio(&mut self, name: &str, cache_file: &Path) {
        if self.audio_stream.is_none() {
            if let Ok(pair) = rodio::OutputStream::try_default() {
                self.audio_stream = Some(pair);
            }
        }   
        if let Some((_, handle)) = &self.audio_stream {
            if let Ok(file) = fs::File::open(cache_file) {
                if let Ok(source) = rodio::Decoder::new(std::io::BufReader::new(file)) {
                    use rodio::Source;
                    let dur = source.total_duration().unwrap_or(Duration::from_secs(7));
                    // ... после self.playing_name = Some(name.to_string())
                    if let Ok(sink) = rodio::Sink::try_new(handle) {
                        sink.append(source);
                        self.audio_sink = Some(sink);
                        self.playing_name = Some(name.to_string());
                        self.play_started_at = Some(Instant::now());
                        self.play_duration = dur.max(Duration::from_secs(1));
                        self.set_status(&format!("Играет пример: {}", name), false);
                        return;
                    }
                }
            }
        }
        self.set_status("Не удалось декодировать аудиофайл.", true);
    }


    fn trigger_self_update(&mut self, info: RemoteAppVersion, ctx: egui::Context) {
        self.is_busy = true;
        self.download_progress = Some(0.0);
        self.set_status(&format!("Скачиваю обновление v{}...", info.version), false);
        let tx = self.tx.clone();
        let base_dir = self.base_dir.clone();
        thread::spawn(move || {
            let res = (|| -> Result<PathBuf, String> {
                let bytes = download_with_progress(&info.exe_url, &tx, &ctx)?;
                let new_exe = base_dir.join("BlitzVoiceManager_new.exe");
                fs::write(&new_exe, &bytes).map_err(|e| e.to_string())?;
                Ok(new_exe)
            })();
            let _ = tx.send(BgEvent::UpdateFinished(res));
            ctx.request_repaint();
        });
    }
    
    fn pick_random_profile(&mut self) {
        let count = self.profiles.iter()
            .filter(|p| if self.active_tab == 1 { p.is_for_blitz } else { !p.is_for_blitz })
            .count();
        if count < 2 {
            return;
        }
        self.roulette_ticks_left = 14;
        self.roulette_delay_ms = 40;
        self.roulette_next_tick = Some(Instant::now());
        self.set_status("🎲 Крутим рулетку озвучек...", false);
    }


    fn set_status(&mut self, text: &str, is_err: bool) {
        self.status_text = text.to_string();
        self.is_status_error = is_err;
    }
}
impl eframe::App for BlitzVoiceApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        while let Ok(ev) = self.rx.try_recv() {
            match ev {
                
                BgEvent::AdConfigLoaded(ad) => {
                    self.ad_config = ad;
                }
                BgEvent::PromoImageLoaded(bytes) => {
                    if let Some(tex) = load_texture_from_bytes(ctx, "promo_banner_remote", &bytes) {
                        self.promo_tex = Some(tex);
                    }
                }

                BgEvent::SsdPercentLoaded(pct) => {
                    self.ad_config.ssd_percent = pct;
                }


                BgEvent::PacksLoaded(Ok(list)) => {
                    self.remote_packs = list;
                    self.rebuild_profiles();
                    self.set_status("Готов к работе. Выбери озвучку из списка слева.", false);
                }
                BgEvent::PacksLoaded(Err(e)) => {
                    self.set_status(&format!("Офлайн режим ({})", e), true);
                }
                BgEvent::VersionChecked(info) => {
                    self.update_info = info;
                }
                BgEvent::DownloadProgress(p) => {
                    self.download_progress = Some(p);
                }
                BgEvent::PreviewLoaded(Ok((name, path))) => {
                    self.is_busy = false;
                    self.download_progress = None;
                    self.play_cached_audio(&name, &path);
                }
                BgEvent::PreviewLoaded(Err(e)) => {
                    self.is_busy = false;
                    self.download_progress = None;
                    self.set_status(&format!("Ошибка загрузки примера: {}", e), true);
                }
                BgEvent::InstallFinished(Ok(name)) => {
                    self.is_busy = false;
                    self.download_progress = None;
                    self.config.active_profile = name.clone();
                    self.save_config();
                    self.rebuild_profiles();
                    self.set_status(&format!("Озвучка «{}» успешно установлена!", name), false);
                }
                BgEvent::InstallFinished(Err(e)) => {
                    self.is_busy = false;
                    self.download_progress = None;
                    self.set_status(&format!("Ошибка установки: {}", e), true);
                }
                BgEvent::UpdateFinished(Ok(new_exe)) => {
                    self.download_progress = None;
                    if let Ok(cur_exe) = std::env::current_exe() {
                    let old_exe = cur_exe.with_extension("old.exe");
                    let _ = fs::remove_file(&old_exe);
                    if fs::rename(&cur_exe, &old_exe).is_ok() {
                        if fs::rename(&new_exe, &cur_exe).is_ok() {
                        let _ = std::process::Command::new(&cur_exe).spawn();
                        std::process::exit(0);
                    }
                }
                }
                }

                BgEvent::UpdateFinished(Err(e)) => {
                    self.is_busy = false;
                    self.download_progress = None;
                    self.set_status(&format!("Ошибка обновления: {}", e), true);
                }
            }
        }
        if let Some(sink) = &self.audio_sink {
            if sink.empty() {
                self.playing_name = None;
                self.play_started_at = None;
                self.audio_sink = None;
                self.set_status("Готов к работе. Выбери озвучку из списка слева.", false);
            } else {
                ctx.request_repaint_after(Duration::from_millis(80));
            }
        }
        
        if self.roulette_ticks_left > 0 {
            ctx.request_repaint_after(Duration::from_millis(16));
            if let Some(next_t) = self.roulette_next_tick {
                if Instant::now() >= next_t {
                    let pool: Vec<VoiceProfileItem> = self.profiles.iter()
                        .filter(|p| if self.active_tab == 1 { p.is_for_blitz } else { !p.is_for_blitz })
                        .filter(|p| self.selected_name.as_deref() != Some(&p.name))
                        .cloned()
                        .collect();

                    if !pool.is_empty() {
                        let nanos = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default().subsec_nanos() as usize;
                        let chosen = pool[nanos % pool.len()].clone();
                        self.selected_name = Some(chosen.name.clone());
                        self.scroll_to_selected = true;
                        self.roulette_ticks_left -= 1;

                        if self.roulette_ticks_left == 0 {
                            self.roulette_next_tick = None;
                            self.set_status(&format!("🎲 Выпала озвучка: «{}»!", chosen.name), false);
                            if !chosen.preview_url.is_empty() {
                                self.toggle_preview(&chosen, ctx.clone());
                            }
                        } else {
                            self.roulette_delay_ms = (self.roulette_delay_ms as f32 * 1.18) as u64;
                            self.roulette_next_tick = Some(Instant::now() + Duration::from_millis(self.roulette_delay_ms));
                            self.set_status(&format!("🎲 Выбираем: {}...", chosen.name), false);
                        }
                    } else {
                        self.roulette_ticks_left = 0;
                    }
                }
            }
        }



        let accent = parse_hex_color(&self.config.accent_color);
        let light = self.config.is_light_theme;
        let bg_main = if light { egui::Color32::from_rgb(243, 244, 246) } else { egui::Color32::from_rgb(18, 20, 23) };
        let bg_header = if light { egui::Color32::WHITE } else { egui::Color32::from_rgb(26, 29, 36) };
        let bg_footer = if light { egui::Color32::from_rgb(229, 231, 235) } else { egui::Color32::from_rgb(22, 25, 32) };
        let bg_card = if light { egui::Color32::WHITE } else { egui::Color32::from_rgb(26, 29, 36) };
        let bg_elem = if light { egui::Color32::from_rgb(229, 231, 235) } else { egui::Color32::from_rgb(37, 42, 52) };
        let border_col = if light { egui::Color32::from_rgb(209, 213, 219) } else { egui::Color32::from_rgb(42, 47, 58) };
        let text_main = if light { egui::Color32::from_rgb(17, 24, 39) } else { egui::Color32::from_rgb(229, 231, 235) };
        let text_muted = egui::Color32::from_rgb(156, 163, 175);
        let mut visuals = if light { egui::Visuals::light() } else { egui::Visuals::dark() };
        visuals.panel_fill = bg_main;
        visuals.window_fill = bg_card;
        visuals.widgets.inactive.bg_fill = bg_elem;
        visuals.widgets.inactive.weak_bg_fill = bg_elem;
        visuals.widgets.hovered.bg_fill = bg_elem.linear_multiply(1.15);
        visuals.widgets.noninteractive.bg_stroke = egui::Stroke::NONE;
        visuals.selection.bg_fill = accent;
        let mut style = (*ctx.style()).clone();
        style.visuals = visuals;
        style.visuals.window_stroke = egui::Stroke::NONE;
        ctx.set_style(style);

        let accent_lum = (accent.r() as u32 * 299 + accent.g() as u32 * 587 + accent.b() as u32 * 114) / 1000;
        let on_accent_text = if accent_lum < 130 { egui::Color32::WHITE } else { egui::Color32::from_rgb(18, 20, 23) };



        egui::TopBottomPanel::top("custom_titlebar")
            .frame(egui::Frame::none().fill(bg_header).inner_margin(egui::Margin::symmetric(18.0, 12.0)))
            .show(ctx, |ui| {
                let titlebar_rect = ui.max_rect();
                if ui.interact(titlebar_rect, egui::Id::new("titlebar_drag"), egui::Sense::click_and_drag()).drag_started() {
                    ctx.send_viewport_cmd(egui::ViewportCommand::StartDrag);
                }
                ui.horizontal(|ui| {
                    ui.label(egui::RichText::new("⚡ BLITZ VOICE MANAGER").size(14.0).strong().color(text_main));
                    ui.add_space(6.0);
                    if ui
                        .add(egui::Label::new(egui::RichText::new("by @putin_blitz").size(12.0).color(egui::Color32::from_rgb(107, 114, 128))).sense(egui::Sense::click()))
                        .on_hover_text(format!("v{} • 🥔 Vedro Edition (Rust Native)", APP_VERSION))
                        .clicked()
                    {
                        let _ = open_url(concat!("https://t.me/putin_blitz"));
                    }
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        ui.spacing_mut().item_spacing.x = 8.0;
                        if ui.add(egui::Button::new(egui::RichText::new(" × ").size(15.0).strong().color(text_muted)).frame(false)).clicked() {
                            ctx.send_viewport_cmd(egui::ViewportCommand::Close);
                        }
                        if ui.add(egui::Button::new(egui::RichText::new(" _ ").size(14.0).strong().color(text_muted)).frame(false)).clicked() {
                            ctx.send_viewport_cmd(egui::ViewportCommand::Minimized(true));
                        }
                        if ui.add(egui::Button::new(egui::RichText::new(" ? ").size(13.0).strong().color(text_muted)).frame(false)).on_hover_text("Инструкция").clicked() {
                            self.show_help = !self.show_help;
                        }
                        if ui.add(egui::Button::new(egui::RichText::new(" ▼ ").size(11.0).color(accent)).frame(false)).on_hover_text("Цвет акцента").clicked() {
                            self.show_palette = !self.show_palette;
                        }
                        let theme_label = if light { "🌙" } else { "☀" };
                        let theme_col = if light { egui::Color32::from_rgb(37, 99, 235) } else { accent };
                        if ui.add(egui::Button::new(egui::RichText::new(theme_label).size(14.0).color(theme_col)).frame(false)).clicked() {
                            self.config.is_light_theme = !self.config.is_light_theme;
                            self.save_config();
                        }

                        if let Some(upd) = self.update_info.clone() {
                            let upd_btn = egui::Button::new(egui::RichText::new(format!("↑ Обновить v{}", upd.version)).size(11.5).strong().color(accent))
                                .fill(accent.linear_multiply(0.18))
                                .stroke(egui::Stroke::new(1.0, accent))
                                .rounding(6.0);
                            if ui.add(upd_btn).clicked() && !self.is_busy {
                                self.trigger_self_update(upd, ctx.clone());
                            }
                        }
                        else {
                            egui::Frame::none()
                                .fill(bg_elem)
                                .stroke(egui::Stroke::new(1.0, border_col))
                                .rounding(6.0)
                                .inner_margin(egui::Margin::symmetric(9.0, 3.0))
                                .show(ui, |ui| {
                                    ui.label(egui::RichText::new(format!("v{}", APP_VERSION)).size(11.5).strong().color(text_main));
                                });
                        }


                    });
                });
            if self.show_palette {
            egui::Window::new("palette_popup")
                .title_bar(false)
                .collapsible(false)
                .resizable(false)
                .anchor(egui::Align2::RIGHT_TOP, egui::vec2(-115.0, 48.0))
                .frame(egui::Frame::none().fill(bg_card).stroke(egui::Stroke::new(1.0, border_col)).rounding(10.0).inner_margin(12.0))
                .order(egui::Order::Foreground)
                .show(ctx, |ui| {
                    let row1 = ["#FF8C00", "#EF4444", "#FACC15", "#22C55E", "#06B6D4"];
                    let row2 = ["#3B82F6", "#8B5CF6", "#EC4899", "#F3F4F6"];

                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing = egui::vec2(8.0, 8.0);
                        for hex in row1 {
                            let c = parse_hex_color(hex);
                            let btn = egui::Button::new("").fill(c).rounding(7.0).min_size(egui::vec2(28.0, 28.0));
                            if ui.add(btn).clicked() {
                                self.config.accent_color = hex.to_string();
                                self.save_config();
                                self.show_palette = false;
                            }
                        }
                    });

                    ui.add_space(8.0);

                    ui.horizontal(|ui| {
                        ui.spacing_mut().item_spacing = egui::vec2(8.0, 8.0);
                        for hex in row2 {
                            let c = parse_hex_color(hex);
                            let btn = egui::Button::new("").fill(c).rounding(7.0).min_size(egui::vec2(28.0, 28.0));
                            if ui.add(btn).clicked() {
                                self.config.accent_color = hex.to_string();
                                self.save_config();
                                self.show_palette = false;
                            }
                        }
                        let custom_btn = egui::Button::new(egui::RichText::new("...").size(13.0).strong().color(text_main))
                            .fill(bg_elem)
                            .stroke(egui::Stroke::new(1.0, border_col))
                            .rounding(7.0)
                            .min_size(egui::vec2(28.0, 28.0));
                        if ui.add(custom_btn).on_hover_text("Свой цвет по RGB").clicked() {
                            self.rgb_r = accent.r().to_string();
                            self.rgb_g = accent.g().to_string();
                            self.rgb_b = accent.b().to_string();
                            self.show_palette = false;
                            self.show_rgb_modal = true;
                        }
                    });
                });
        }
            if self.show_rgb_modal {
            let screen_rect = ctx.screen_rect();
            egui::Area::new(egui::Id::new("rgb_backdrop"))
                .fixed_pos(screen_rect.min)
                .order(egui::Order::Foreground)
                .show(ctx, |ui| {
                    let resp = ui.allocate_response(screen_rect.size(), egui::Sense::click());
                    ui.painter().rect_filled(screen_rect, 0.0, egui::Color32::from_black_alpha(150));
                    if resp.clicked() {
                        self.show_rgb_modal = false;
                    }
                });

            let r_val = self.rgb_r.trim().parse::<u8>().unwrap_or(0);
            let g_val = self.rgb_g.trim().parse::<u8>().unwrap_or(0);
            let b_val = self.rgb_b.trim().parse::<u8>().unwrap_or(0);
            let preview_col = egui::Color32::from_rgb(r_val, g_val, b_val);
            let prev_lum = (r_val as u32 * 299 + g_val as u32 * 587 + b_val as u32 * 114) / 1000;
            let prev_btn_text = if prev_lum < 130 { egui::Color32::WHITE } else { egui::Color32::from_rgb(18, 20, 23) };

            egui::Window::new("rgb_modal")
                .title_bar(false)
                .collapsible(false)
                .resizable(false)
                .anchor(egui::Align2::CENTER_CENTER, egui::vec2(0.0, 0.0))
                .fixed_size(egui::vec2(380.0, 235.0))
                .frame(egui::Frame::none().fill(bg_card).stroke(egui::Stroke::new(1.0, border_col)).rounding(12.0).inner_margin(20.0))
                .order(egui::Order::Tooltip)
                .show(ctx, |ui| {
                    ui.label(egui::RichText::new("СВОЙ ЦВЕТ ПО RGB (0 – 255)").size(13.0).strong().color(text_main));
                    ui.add_space(9.0);

                    let (rect, _) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 28.0), egui::Sense::hover());
                    ui.painter().rect_filled(rect, 7.0, preview_col);

                    ui.add_space(9.0);

                    ui.columns(3, |cols| {
                        let fields = [
                            ("R", &mut self.rgb_r),
                            ("G", &mut self.rgb_g),
                            ("B", &mut self.rgb_b),
                        ];
                        for (idx, (label, val_str)) in fields.into_iter().enumerate() {
                            cols[idx].vertical_centered(|ui| {
                                ui.label(egui::RichText::new(label).size(11.0).color(text_muted));
                                ui.add_space(4.0);
                                egui::Frame::none()
                                    .fill(bg_elem)
                                    .stroke(egui::Stroke::new(1.0, border_col))
                                    .rounding(6.0)
                                    .inner_margin(egui::Margin::symmetric(8.0, 6.0))
                                    .show(ui, |ui| {
                                        ui.add(
                                            egui::TextEdit::singleline(val_str)
                                                .frame(false)
                                                .horizontal_align(egui::Align::Center)
                                                .desired_width(f32::INFINITY),
                                        );
                                    });
                            });
                        }
                    });


                    ui.add_space(14.0);

                    ui.horizontal(|ui| {
                        let btn_w = (ui.available_width() - 10.0) * 0.5;
                        let apply_btn = egui::Button::new(egui::RichText::new("Применить").size(13.0).strong().color(prev_btn_text))
                            .fill(preview_col)
                            .rounding(7.0)
                            .min_size(egui::vec2(btn_w, 36.0));
                        if ui.add(apply_btn).clicked() {
                            self.config.accent_color = format!("#{:02X}{:02X}{:02X}", r_val, g_val, b_val);
                            self.save_config();
                            self.show_rgb_modal = false;
                        }
                        let cancel_btn = egui::Button::new(egui::RichText::new("Отмена").size(13.0).strong().color(text_main))
                            .fill(bg_elem)
                            .rounding(7.0)
                            .min_size(egui::vec2(btn_w, 36.0));
                        if ui.add(cancel_btn).clicked() {
                            self.show_rgb_modal = false;
                        }
                    });
                });
        }


                        if self.show_help {
            let screen_rect = ctx.screen_rect();
            egui::Area::new(egui::Id::new("about_backdrop"))
                .fixed_pos(screen_rect.min)
                .order(egui::Order::Foreground)
                .show(ctx, |ui| {
                    let resp = ui.allocate_response(screen_rect.size(), egui::Sense::click());
                    ui.painter().rect_filled(screen_rect, 0.0, egui::Color32::from_black_alpha(150));
                    if resp.clicked() {
                        self.show_help = false;
                    }
                });

                        let modal_rect = egui::Rect::from_center_size(screen_rect.center(), egui::vec2(450.0, 240.0));
            egui::Area::new(egui::Id::new("about_modal_area"))
                .fixed_pos(modal_rect.min)
                .order(egui::Order::Tooltip)
                .show(ctx, |ui| {
                    egui::Frame::none()
                        .fill(bg_card)
                        .stroke(egui::Stroke::new(1.0, border_col))
                        .rounding(12.0)
                        .inner_margin(22.0)
                        .show(ui, |ui| {
                            ui.set_width(406.0);
                            ui.horizontal(|ui| {
                                ui.label(egui::RichText::new("⚡ О ПРОГРАММЕ: BLITZ VOICE MANAGER").size(14.5).strong().color(accent));
                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                    if ui.add(egui::Button::new(egui::RichText::new(" × ").size(16.0).strong().color(text_muted)).frame(false)).clicked() {
                                        self.show_help = false;
                                    }
                                });
                            });
                            ui.add_space(10.0);
                            ui.label(egui::RichText::new(format!("Версия {} • Автор: @putin_blitz", APP_VERSION)).size(13.0).color(text_muted));
                            ui.add_space(14.0);
                            for line in [
                                "• Хранит оригинальную озвучку для отката в один клик.",
                                "• Сверяет файлы по размеру и SHA-256 без лишней перезаписи.",
                                "• Проверяет обновы в фоне и скачивает новые паки с GitHub.",
                            ] {
                                ui.label(egui::RichText::new(line).size(12.5).color(text_main));
                                ui.add_space(5.0);
                            }
                            ui.add_space(16.0);
                            ui.horizontal(|ui| {
                                let btn_w = (ui.available_width() - 10.0) * 0.5;
                                let gh_btn = egui::Button::new(egui::RichText::new("Открыть GitHub").size(13.0).strong().color(egui::Color32::from_rgb(18, 20, 23)))
                                    .fill(accent)
                                    .rounding(7.0)
                                    .min_size(egui::vec2(btn_w, 38.0));
                                if ui.add(gh_btn).clicked() {
                                    open_url("https://github.com/ipsoyob/BlitzVoiceManager");
                                }
                                let close_btn = egui::Button::new(egui::RichText::new("Закрыть").size(13.0).strong().color(text_main))
                                    .fill(bg_elem)
                                    .rounding(7.0)
                                    .min_size(egui::vec2(btn_w, 38.0));
                                if ui.add(close_btn).clicked() {
                                    self.show_help = false;
                                }
                            });
                        });
                });

        }

            });

            egui::TopBottomPanel::bottom("bottom_status")
            .frame(egui::Frame::none().fill(bg_footer).inner_margin(egui::Margin::symmetric(18.0, 9.0)))
            .show(ctx, |ui| {
                if let Some(progress) = self.download_progress {
                    let bar_rect = egui::Rect::from_min_size(
                        ui.min_rect().min - egui::vec2(18.0, 9.0),
                        egui::vec2(ui.available_width() + 36.0, 3.0),
                    );
                    ui.painter().rect_filled(bar_rect, 0.0, border_col);
                    let fill_rect = egui::Rect::from_min_size(
                        bar_rect.min,
                        egui::vec2(bar_rect.width() * progress.clamp(0.0, 1.0), 3.0),
                    );
                    ui.painter().rect_filled(fill_rect, 0.0, accent);
                }

                ui.horizontal(|ui| {
                    let st_col = if self.is_status_error { egui::Color32::from_rgb(248, 113, 113) } else { text_muted };
                    let label_txt = if let Some(p) = self.download_progress {
                        format!("{} ({:.0}%)", self.status_text, p * 100.0)
                    } else {
                        self.status_text.clone()
                    };

                    let left_w = (ui.available_width() - 485.0).max(120.0);
                    ui.allocate_ui_with_layout(
                        egui::vec2(left_w, 22.0),
                        egui::Layout::left_to_right(egui::Align::Center),

                        |ui| {
                            ui.add(egui::Label::new(egui::RichText::new(label_txt).size(11.5).color(st_col)).truncate());
                        },
                    );

                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        ui.spacing_mut().item_spacing.x = 8.0;

                            egui::Frame::none()
                            .fill(bg_elem)
                            .stroke(egui::Stroke::new(1.0, border_col))
                            .rounding(6.0)
                            .inner_margin(egui::Margin::symmetric(8.0, 3.0))
                            .show(ui, |ui| {
                                ui.horizontal(|ui| {
                                    ui.spacing_mut().item_spacing.x = 4.0;
                                    if let Some(ref upd) = self.update_info {
                                        ui.label(egui::RichText::new("↑").size(10.5).strong().color(accent));
                                        ui.label(egui::RichText::new(format!("v{} • Доступно обновление", upd.version)).size(11.0).strong().color(accent));
                                    } else {
                                        ui.label(egui::RichText::new("●").size(10.0).color(egui::Color32::from_rgb(16, 185, 129)));
                                        ui.label(egui::RichText::new(format!("v{} • Актуально", APP_VERSION)).size(11.0).color(text_muted));
                                    }
                                });
                            });


                        let share_btn = egui::Button::new(egui::RichText::new("🔗 Поделиться с другом").size(11.5).color(text_main))
                            .fill(bg_elem)
                            .stroke(egui::Stroke::new(1.0, border_col))
                            .rounding(6.0);
                        if ui.add(share_btn).on_hover_text("Скопировать приглашение со ссылкой для друга").clicked() {
                            ctx.copy_text("Зацени прогу с озвучками для Tanks Blitz в 1 клик (160+ паков + без цензуры): https://ipsoyob.github.io (ТГК: https://t.me/putin_blitz)".to_string());
                            self.set_status("Ссылка скопирована! Отправь её другу.", false);
                        }

                        if ui.add(egui::Label::new(egui::RichText::new("t.me/putin_blitz").size(11.5).color(text_muted)).sense(egui::Sense::click())).clicked() {
                            open_url("https://t.me/putin_blitz");
                        }

                        let ssd_pct = self.ad_config.ssd_percent.min(100);
                        let ssd_label = format!("💾 На новый SSD • {}%", ssd_pct);
                        let donate_btn = egui::Button::new(
                            egui::RichText::new(ssd_label).size(11.5).strong().color(accent),
                        )
                        .fill(accent.linear_multiply(0.16))
                        .stroke(egui::Stroke::new(1.0, accent))
                        .rounding(6.0);
                        let resp = ui.add(donate_btn).on_hover_text("Поддержать автора на новый SSD");
                        if ssd_pct > 0 {
                            let prog_w = (resp.rect.width() - 4.0) * (ssd_pct as f32 / 100.0);
                            let prog_rect = egui::Rect::from_min_size(
                                egui::pos2(resp.rect.min.x + 2.0, resp.rect.max.y - 3.0),
                                egui::vec2(prog_w.max(0.0), 2.5),
                            );
                            ui.painter().rect_filled(prog_rect, 2.0, accent);
                        }
                        if resp.clicked() {
                            open_url("https://yoomoney.ru/fundraise/1MC7V66STTN.261224");
                        }
                    });
                });
            });


            egui::CentralPanel::default()
            .frame(egui::Frame::none().fill(bg_main).inner_margin(egui::Margin::symmetric(18.0, 14.0)))
            .show(ctx, |ui| {
                let total_h = ui.available_height();
                let right_w = (ui.available_width() - 374.0 - 16.0).max(200.0);
                ui.horizontal(|ui| {
                    ui.allocate_ui_with_layout(
                        egui::vec2(374.0, total_h),
                        egui::Layout::top_down(egui::Align::Min),

                        |ui| {
                            egui::Frame::none()
                                .fill(bg_card)
                                .stroke(egui::Stroke::new(1.0_f32, border_col))
                                .rounding(10.0)
                                .inner_margin(14.0)
                                .show(ui, |ui| {
                                    ui.set_width(346.0);
                                    ui.set_height(total_h - 28.0);
                        ui.set_min_height(ui.available_height());
                        ui.horizontal(|ui| {
                            ui.label(egui::RichText::new("БИБЛИОТЕКА ОЗВУЧЕК").size(11.0).strong().color(text_muted));
                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                if ui.add(egui::Label::new(egui::RichText::new("Папка").size(11.5).color(text_muted)).sense(egui::Sense::click())).on_hover_text("Открыть папку Profiles").clicked() {
                                    let _ = open::that(&self.profiles_root);
                                }
                            });
                        });
                        ui.add_space(8.0);

                        let stats_h = 62.0;
                        let (stats_rect, _) = ui.allocate_exact_size(egui::vec2(ui.available_width(), stats_h), egui::Sense::hover());
                        ui.painter().rect_filled(stats_rect, 8.0, bg_elem);
                        if let Some(tex) = &self.stats_tex {
                            paint_cover_texture(ui.painter(), tex, stats_rect, 8.0, egui::Color32::WHITE);
                        }
                        ui.painter().rect_stroke(stats_rect, 8.0, egui::Stroke::new(1.0, border_col));

                        let packs_cnt = self.profiles.len();
                        let favs_cnt = self.config.favorites.len();

                        ui.allocate_new_ui(egui::UiBuilder::new().max_rect(stats_rect.shrink2(egui::vec2(14.0, 6.0))), |ui| {
                            ui.horizontal(|ui| {
                                ui.spacing_mut().item_spacing.x = 28.0;
                                let cols = [
                                    ("🎵", format!("{}", packs_cnt), "Паков в базе", accent),
                                    ("♡", format!("{}", favs_cnt), "В избранном", egui::Color32::from_rgb(248, 113, 113)),
                                ];
                                for (ico, num, lbl, col) in cols {
                                    ui.vertical(|ui| {
                                        ui.spacing_mut().item_spacing.y = 1.0;
                                        ui.horizontal(|ui| {
                                            ui.spacing_mut().item_spacing.x = 5.0;
                                            ui.label(egui::RichText::new(ico).size(13.5).color(col));
                                            ui.label(egui::RichText::new(num).size(15.5).strong().color(egui::Color32::WHITE));
                                        });
                                        ui.label(egui::RichText::new(lbl).size(10.5).color(egui::Color32::from_rgb(209, 213, 219)));
                                    });
                                }
                            });
                        });

                        ui.advance_cursor_after_rect(stats_rect);
                        ui.add_space(10.0);

                        let tab_w = (ui.available_width() - 6.0) * 0.5;
                        ui.horizontal(|ui| {
                            let t0_fill = if self.active_tab == 0 { accent } else { bg_elem };
                            let t0_text = if self.active_tab == 0 { on_accent_text } else { text_main };
                            if ui.add(egui::Button::new(egui::RichText::new("⚡ Наши озвучки").size(12.0).strong().color(t0_text)).fill(t0_fill).rounding(7.0).min_size(egui::vec2(tab_w, 30.0))).clicked() {
                                self.active_tab = 0;
                            }
                            let t1_fill = if self.active_tab == 1 { accent } else { bg_elem };
                            let t1_text = if self.active_tab == 1 { on_accent_text } else { text_main };
                            if ui.add(egui::Button::new(egui::RichText::new("ForBlitz").size(12.0).strong().color(t1_text)).fill(t1_fill).rounding(7.0).min_size(egui::vec2(tab_w, 30.0))).clicked() {
                                self.active_tab = 1;
                            }
                        });

                        ui.add_space(8.0);
                        egui::Frame::none().fill(bg_elem).rounding(8.0).inner_margin(egui::Margin::symmetric(10.0, 5.0)).show(ui, |ui| {
                            ui.horizontal(|ui| {
                                ui.label(egui::RichText::new("🔍").color(text_muted));
                                let search_w = (ui.available_width() - 94.0).max(60.0);
                                ui.add(egui::TextEdit::singleline(&mut self.search_query).frame(false).hint_text("Поиск озвучки...").desired_width(search_w));
                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                    let rnd_btn = egui::Button::new(egui::RichText::new("🎲 Рандом").size(11.5).strong().color(accent))
                                        .fill(accent.linear_multiply(0.16))
                                        .stroke(egui::Stroke::new(1.0, accent))
                                        .rounding(6.0)
                                        .min_size(egui::vec2(82.0, 22.0));
                                    if ui.add_enabled(self.roulette_ticks_left == 0, rnd_btn)
                                        .on_hover_text("Запустить рулетку случайной озвучки")
                                        .clicked()
                                    {
                                        self.pick_random_profile();
                                    }
                                });
                            });

                        });


                        ui.add_space(6.0);
                        ui.horizontal(|ui| {
                            ui.spacing_mut().item_spacing.x = 5.0;
                            let selected_item = self.selected_name.as_ref().and_then(|n| self.profiles.iter().find(|p| &p.name == n)).cloned();
                            let can_del = selected_item.as_ref().map(|i| i.is_downloaded).unwrap_or(false);

                            if ui.add(egui::Button::new(egui::RichText::new("+ Свой (.dvpl)").size(11.5).color(text_main)).fill(bg_elem).rounding(7.0).min_size(egui::vec2(118.0, 28.0))).clicked() {
                                self.import_custom_mod();
                            }

                            let del_btn = egui::Button::new(egui::RichText::new("×").size(13.0).color(if can_del { text_main } else { text_muted }))
                                .fill(bg_elem)
                                .rounding(7.0)
                                .min_size(egui::vec2(28.0, 28.0));
                            if ui.add_enabled(can_del, del_btn).on_hover_text("Удалить локальный файл выбранной озвучки").clicked() {
                                if let Some(it) = selected_item {
                                    let _ = fs::remove_dir_all(&it.folder_path);
                                    self.rebuild_profiles();
                                    self.set_status(&format!("Локальный файл «{}» удалён", it.name), false);
                                }
                            }

                            let upd_w = ui.available_width();
                            if ui.add(egui::Button::new(egui::RichText::new("↻ Обновить с GitHub").size(11.5).strong().color(text_main)).fill(bg_elem).rounding(7.0).min_size(egui::vec2(upd_w, 28.0))).clicked() {
                                self.set_status("Обновляю список с GitHub...", false);
                                self.fetch_remote_data();
                            }
                        });

                        if self.active_tab == 1 {
                            ui.add_space(8.0);
                            egui::Frame::none().fill(accent.linear_multiply(0.15)).stroke(egui::Stroke::new(1.0, accent)).rounding(7.0).inner_margin(egui::Margin::symmetric(9.0, 7.0)).show(ui, |ui| {
                                ui.label(egui::RichText::new("⚠ Моды взяты с ForBlitz от сторонних авторов. Автор проги не несёт ответственности за баги после обнов игры если что-то пойдёт не так, жми «Сток».").size(10.5).color(text_main));
                            });
                        }

                        ui.add_space(8.0);
                        let query = self.search_query.trim().to_lowercase();
                        let filtered: Vec<VoiceProfileItem> = self.profiles.iter()
                            .filter(|p| if self.active_tab == 1 { p.is_for_blitz } else { !p.is_for_blitz })
                            .filter(|p| query.is_empty() || p.name.to_lowercase().contains(&query))
                            .cloned()
                            .collect();

                        let bottom_reserved = if self.playing_name.is_some() { 56.0 } else { 4.0 };
                        let scroll_h = (ui.available_height() - bottom_reserved).max(120.0);

                        egui::ScrollArea::vertical().max_height(scroll_h).auto_shrink([false, false]).show(ui, |ui| {
                            if filtered.is_empty() {
                                ui.add_space(40.0);
                                ui.centered_and_justified(|ui| {
                                    ui.label(egui::RichText::new("Ничего не найдено").color(text_muted));
                                });
                                return;
                            }
                            for item in &filtered {
                                let is_sel = self.selected_name.as_deref() == Some(&item.name);
                                let is_fav = self.config.favorites.iter().any(|f| f.eq_ignore_ascii_case(&item.name));
                                let item_stroke = if is_sel { egui::Stroke::new(1.5, accent) } else { egui::Stroke::new(1.0, border_col) };
                                let item_fill = if light { egui::Color32::from_rgb(243, 244, 246) } else { egui::Color32::from_rgb(34, 38, 48) };
                                let frame_resp = egui::Frame::none().fill(item_fill).stroke(item_stroke).rounding(8.0).inner_margin(egui::Margin::symmetric(8.0, 6.0)).show(ui, |ui| {
                                    ui.horizontal(|ui| {
                                        let badge_txt = if item.is_for_blitz {
                                            if item.is_downloaded { "FORBLITZ ✓" } else { "FORBLITZ" }
                                        } else if item.is_official {
                                            if item.is_downloaded { "ОФИЦ ✓" } else { "ОФИЦ" }
                                        } else {
                                            "МОД ✓"
                                        };
                                        let badge_accent = if light {
                                            let lum = (accent.r() as u32 * 299 + accent.g() as u32 * 587 + accent.b() as u32 * 114) / 1000;
                                            if lum > 170 { accent.linear_multiply(0.65) } else { accent }
                                        } else {
                                            accent
                                        };

                                        let badge_fill = if item.is_downloaded {
                                            badge_accent
                                        } else if item.is_official {
                                            badge_accent.linear_multiply(0.15)
                                        } else {
                                            bg_elem
                                        };
                                        let badge_text_col = if item.is_downloaded {
                                            if light { egui::Color32::WHITE } else { on_accent_text }
                                        } else if item.is_official {
                                            badge_accent
                                        } else {
                                            text_muted
                                        };

                                        egui::Frame::none()
                                            .fill(badge_fill)
                                            .stroke(egui::Stroke::new(1.0_f32, if item.is_official { badge_accent } else { border_col }))
                                            .rounding(4.0)
                                            .inner_margin(egui::Margin::symmetric(5.0, 1.0))
                                            .show(ui, |ui| {
                                                ui.label(egui::RichText::new(badge_txt).size(9.0).strong().color(badge_text_col));
                                            });
                                        

                                        ui.add_space(4.0);
                                        let mut right_icons_w = 26.0;
                                        if !item.page_url.is_empty() { right_icons_w += 28.0; }
                                        if !item.preview_url.is_empty() { right_icons_w += 24.0; }
                                        let text_max_w = (ui.available_width() - right_icons_w).max(60.0);
                                        let (rect, resp) = ui.allocate_exact_size(
                                            egui::vec2(text_max_w, 22.0),
                                            egui::Sense::click(),
                                        );
                                        
                                        if resp.clicked() {
                                            self.selected_name = Some(item.name.clone());
                                        }

                                        ui.allocate_new_ui(
                                            egui::UiBuilder::new().max_rect(rect),

                                            |ui| {
                                                ui.with_layout(
                                                    egui::Layout::left_to_right(egui::Align::Center),

                                                    |ui| {
                                                        ui.add(
                                                            egui::Label::new(
                                                                egui::RichText::new(&item.name)
                                                                    .size(13.5)
                                                                    .color(text_main),
                                                            )
                                                            .truncate()
                                                            .selectable(false),
                                                        );
                                                    },
                                                );
                                            },
                                        );

                                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                            let fav_txt = if is_fav { "♥" } else { "♡" };
                                            let fav_col = if is_fav { accent } else { text_muted };
                                            if ui.add(egui::Button::new(egui::RichText::new(fav_txt).size(15.0).color(fav_col)).frame(false)).clicked() {
                                                if is_fav { self.config.favorites.retain(|f| !f.eq_ignore_ascii_case(&item.name)); } else { self.config.favorites.push(item.name.clone()); }
                                                self.save_config();
                                                self.rebuild_profiles();
                                            }
                                            if !item.page_url.is_empty() {
                                                let web_btn = egui::Button::new(egui::RichText::new("↗").size(12.5).strong().color(text_main)).fill(bg_elem).stroke(egui::Stroke::new(1.0_f32, border_col)).rounding(4.0).min_size(egui::vec2(23.0, 21.0));
                                                if ui.add(web_btn).on_hover_text("Открыть страницу мода на ForBlitz").clicked() {
                                                    open_url(&item.page_url);
                                                }
                                            }

                                            if !item.preview_url.is_empty() {
                                                let is_playing = self.playing_name.as_deref() == Some(&item.name);
                                                let play_icon = if is_playing { "⏹" } else { "▶" };
                                                let play_col = if is_playing { badge_accent } else { text_muted };
                                                if ui.add(egui::Button::new(egui::RichText::new(play_icon).size(12.0).color(play_col)).frame(false)).on_hover_text("Прослушать пример").clicked() {
                                                    self.toggle_preview(item, ctx.clone());
                                                }
                                            }
                                        });
                                    });
                                });
                                if is_sel && self.scroll_to_selected {
                                    frame_resp.response.scroll_to_me(Some(egui::Align::Center));
                                    self.scroll_to_selected = false;
                                }
                                ui.add_space(4.0);
                            }
                        });

                        if let Some(playing) = self.playing_name.clone() {
                            ui.with_layout(egui::Layout::bottom_up(egui::Align::Center), |ui| {
                                egui::Frame::none()
                                    .fill(bg_elem)
                                    .stroke(egui::Stroke::new(1.0, accent.linear_multiply(0.55)))
                                    .rounding(8.0)
                                    .inner_margin(egui::Margin::symmetric(10.0, 7.0))
                                    .show(ui, |ui| {
                                        ui.horizontal(|ui| {
                                            let stop_btn = egui::Button::new(egui::RichText::new("⏹").size(11.0).strong().color(on_accent_text))
                                                .fill(accent)
                                                .rounding(12.0)
                                                .min_size(egui::vec2(24.0, 24.0));
                                            if ui.add(stop_btn).clicked() {
                                                if let Some(sink) = self.audio_sink.take() {
                                                    sink.stop();
                                                }
                                                self.playing_name = None;
                                                self.play_started_at = None;
                                                self.set_status("Предпрослушка остановлена.", false);
                                            }
                                            ui.vertical(|ui| {
                                                ui.spacing_mut().item_spacing.y = 3.0;
                                                let elapsed = self.play_started_at.map(|t| t.elapsed()).unwrap_or_default();
                                                let total_s = self.play_duration.as_secs().max(1);
                                                let cur_s = elapsed.as_secs().min(total_s);
                                                let frac = (elapsed.as_secs_f32() / self.play_duration.as_secs_f32()).clamp(0.0, 1.0);
                                                ui.horizontal(|ui| {
                                                    ui.add(egui::Label::new(egui::RichText::new(format!("{} — Пример", playing)).size(11.0).strong().color(text_main)).truncate());
                                                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                                        ui.label(egui::RichText::new(format!("{:02}:{:02} / {:02}:{:02}", cur_s / 60, cur_s % 60, total_s / 60, total_s % 60)).size(10.0).color(text_muted));
                                                    });
                                                });
                                                let (bar_r, _) = ui.allocate_exact_size(egui::vec2(ui.available_width(), 3.5), egui::Sense::hover());
                                                ui.painter().rect_filled(bar_r, 2.0, border_col);
                                                let fill_r = egui::Rect::from_min_size(bar_r.min, egui::vec2(bar_r.width() * frac, 3.5));
                                                ui.painter().rect_filled(fill_r, 2.0, accent);
                                            });
                                        });
                                    });
                            });
                        }

                    });
                });

                ui.add_space(16.0);

                ui.allocate_ui_with_layout(
                        egui::vec2(right_w, total_h),
                        egui::Layout::top_down(egui::Align::Min),

                        |ui| {
                        egui::Frame::none().fill(bg_card).stroke(egui::Stroke::new(1.0_f32, border_col)).rounding(10.0).inner_margin(14.0).show(ui, |ui| {
                        ui.set_width(ui.available_width());
                        ui.horizontal(|ui| {
                            let lbl = if self.is_eu() { "ПАПКА ИГРЫ • WOT BLITZ (EU)" } else { "ПАПКА ИГРЫ • TANKS BLITZ (RU)" };
                            ui.label(egui::RichText::new(lbl).size(11.0).strong().color(text_muted));

                                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                ui.spacing_mut().item_spacing.x = 6.0;
                                let eu_active = self.is_eu();

                                // Кнопка EU с картинкой
                                let (eu_rect, eu_resp) = ui.allocate_exact_size(egui::vec2(56.0, 24.0), egui::Sense::click());
                                ui.painter().rect_filled(eu_rect, 6.0, if eu_active { accent } else { bg_elem });
                                if !eu_active {
                                    ui.painter().rect_stroke(eu_rect, 6.0, egui::Stroke::new(1.0, border_col));
                                }
                                if let Some(tex) = &self.eu_icon_tex {
                                    let icon_rect = egui::Rect::from_min_size(eu_rect.min + egui::vec2(5.0, 4.0), egui::vec2(16.0, 16.0));
                                    paint_cover_texture(ui.painter(), tex, icon_rect, 3.0, egui::Color32::WHITE);
                                }
                                ui.painter().text(
                                    eu_rect.min + egui::vec2(26.0, 12.0),
                                    egui::Align2::LEFT_CENTER,
                                    "EU",
                                    egui::FontId::proportional(11.0),
                                    if eu_active { on_accent_text } else { text_muted },
                                );
                                if eu_resp.on_hover_text("WoT Blitz (EU / Steam)").clicked() && !eu_active {
                                    self.config.region = "EU".to_string();
                                    self.save_config();
                                    self.rebuild_profiles();
                                    self.set_status("Регион переключён на EU (WoT Blitz).", false);
                                }

                                // Кнопка RU с картинкой
                                let (ru_rect, ru_resp) = ui.allocate_exact_size(egui::vec2(56.0, 24.0), egui::Sense::click());
                                ui.painter().rect_filled(ru_rect, 6.0, if !eu_active { accent } else { bg_elem });
                                if eu_active {
                                    ui.painter().rect_stroke(ru_rect, 6.0, egui::Stroke::new(1.0, border_col));
                                }
                                if let Some(tex) = &self.ru_icon_tex {
                                    let icon_rect = egui::Rect::from_min_size(ru_rect.min + egui::vec2(5.0, 4.0), egui::vec2(16.0, 16.0));
                                    paint_cover_texture(ui.painter(), tex, icon_rect, 3.0, egui::Color32::WHITE);
                                }
                                ui.painter().text(
                                    ru_rect.min + egui::vec2(26.0, 12.0),
                                    egui::Align2::LEFT_CENTER,
                                    "RU",
                                    egui::FontId::proportional(11.0),
                                    if !eu_active { on_accent_text } else { text_muted },
                                );
                                if ru_resp.on_hover_text("Tanks Blitz (RU / Lesta)").clicked() && eu_active {
                                    self.config.region = "RU".to_string();
                                    self.save_config();
                                    self.rebuild_profiles();
                                    self.set_status("Регион переключён на RU (Tanks Blitz).", false);
                                }
                            });
                        });

                        ui.add_space(8.0);
                        ui.horizontal(|ui| {
                            let cur_p = self.current_game_path().to_string();
                            let path_str = if cur_p.is_empty() { "Не найдена — нажми «Обзор...»" } else { &cur_p };
                            let path_w = (ui.available_width() - 92.0).max(80.0);
                            ui.allocate_ui_with_layout(egui::vec2(path_w, 32.0), egui::Layout::left_to_right(egui::Align::Center), |ui| {
                                ui.add(egui::Label::new(egui::RichText::new(path_str).size(12.5).color(text_main)).truncate());
                            });
                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                if ui.add(egui::Button::new(egui::RichText::new("Обзор...").size(12.5).strong().color(text_main)).fill(bg_elem).rounding(7.0).min_size(egui::vec2(84.0, 32.0))).clicked() {
                                    if let Some(dir) = rfd::FileDialog::new().pick_folder() {
                                        let data_dir = if dir.join("Data").join("WwiseSound").exists() { dir.join("Data") } else { dir };
                                        if data_dir.join("WwiseSound").exists() {
                                            self.set_current_game_path(data_dir.to_string_lossy().to_string());
                                            self.save_config();
                                            self.rebuild_profiles();
                                            self.set_status(&format!("Папка игры ({}) успешно привязана.", self.config.region), false);
                                        } else {
                                            self.set_status("Ошибка: внутри выбранной папки не найдена папка WwiseSound!", true);
                                        }
                                    }
                                }
                            });
                        });
                    });


                    ui.add_space(9.0);

                    egui::Frame::none().fill(bg_card).stroke(egui::Stroke::new(1.0_f32, border_col)).rounding(10.0).inner_margin(16.0).show(ui, |ui| {
                        ui.horizontal(|ui| {
                            ui.label(egui::RichText::new("ТЕКУЩИЙ СТАТУС").size(11.0).strong().color(text_muted));
                            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                                ui.label(egui::RichText::new("Бэкап оригинала: есть").size(11.0).color(egui::Color32::from_rgb(16, 185, 129)));
                            });
                        });
                        ui.add_space(6.0);
                        let st_col = if self.config.active_profile == "Оригинальная озвучка" { egui::Color32::from_rgb(16, 185, 129) } else { accent };
                        let active_txt = if self.config.active_profile.is_empty() { "Активно: Не определено".to_string() } else { format!("Активно: {}", self.config.active_profile) };
                        ui.label(egui::RichText::new(active_txt).size(18.0).strong().color(st_col));
                        ui.add_space(6.0);
                        ui.label(egui::RichText::new("В настройках игры обязательно выключи «Национальную озвучку экипажа»").size(12.0).color(text_muted));
                    });

                    ui.add_space(9.0);

                    egui::Frame::none().fill(bg_card).stroke(egui::Stroke::new(1.0_f32, border_col)).rounding(10.0).inner_margin(14.0).show(ui, |ui| {
                        ui.set_width(ui.available_width());
                        ui.set_min_height(ui.available_height());

                            if self.ad_config.promo.enabled {
                            let promo = self.ad_config.promo.clone();
                            let p_accent = parse_hex_color(&promo.accent_hex);
                            let banner_h = 84.0;
                            let (b_rect, b_resp) = ui.allocate_exact_size(egui::vec2(ui.available_width(), banner_h), egui::Sense::click());
                            if b_resp.clicked() {
                                open_url(&promo.url);
                            }

                            ui.painter().rect_filled(b_rect, 9.0, p_accent.linear_multiply(0.22));
                            if let Some(tex) = &self.promo_tex {
                                paint_cover_texture(ui.painter(), tex, b_rect, 9.0, egui::Color32::WHITE);
                            }
                            ui.painter().rect_stroke(b_rect, 9.0, egui::Stroke::new(1.0, p_accent.linear_multiply(0.65)));

                            let inner_rect = b_rect.shrink2(egui::vec2(12.0, 9.0));
                            ui.allocate_new_ui(egui::UiBuilder::new().max_rect(inner_rect), |ui| {
                                ui.vertical(|ui| {
                                    ui.spacing_mut().item_spacing.y = 6.0;
                                    ui.horizontal(|ui| {
                                        ui.spacing_mut().item_spacing.x = 6.0;
                                        egui::Frame::none()
                                            .fill(p_accent)
                                            .rounding(4.0)
                                            .inner_margin(egui::Margin::symmetric(6.0, 1.5))
                                            .show(ui, |ui| {
                                                ui.label(egui::RichText::new(&promo.badge).size(9.5).strong().color(egui::Color32::WHITE));
                                            });
                                            let go_btn = egui::Button::new(egui::RichText::new(&promo.btn_text).size(11.0).strong().color(egui::Color32::WHITE))
                                            .fill(p_accent)
                                            .rounding(5.0)
                                            .min_size(egui::vec2(78.0, 20.0));

                                        if ui.add(go_btn).clicked() {
                                            open_url(&promo.url);
                                        }
                                    });
                                    ui.label(egui::RichText::new(&promo.title).size(13.0).strong().color(egui::Color32::WHITE));
                                });
                            });
                            ui.add_space(9.0);
                        }


                        let selected_item = self.selected_name.as_ref().and_then(|n| self.profiles.iter().find(|p| &p.name == n)).cloned();
                        let is_already_active = selected_item
                            .as_ref()
                            .map(|it| self.config.active_profile.eq_ignore_ascii_case(&it.name))
                            .unwrap_or(false);

                        let install_label = match &selected_item {
                            Some(it) if is_already_active => format!("✓ УСТАНОВЛЕНО: {}", it.name.to_uppercase()),
                            Some(it) => format!("УСТАНОВИТЬ: {}", it.name.to_uppercase()),
                            None => "ВЫБЕРИТЕ ОЗВУЧКУ СЛЕВА".to_string(),
                        };

                        let btn_fill = if is_already_active {
                            egui::Color32::from_rgb(16, 185, 129)
                        } else {
                            accent
                        };
                        let btn_text_col = if is_already_active {
                            egui::Color32::from_rgb(18, 20, 23)
                        } else {
                            on_accent_text
                        };

                        let install_btn = egui::Button::new(egui::RichText::new(install_label).size(13.5).strong().color(btn_text_col))
                            .fill(btn_fill)
                            .rounding(7.0)
                            .min_size(egui::vec2(ui.available_width(), 40.0));
                        if ui.add_enabled(!self.is_busy && selected_item.is_some() && !is_already_active, install_btn).clicked() {
                            if let Some(it) = selected_item {
                                self.install_profile(it, ctx.clone());
                            }
                        }

                        ui.add_space(7.0);
                        let stock_btn = egui::Button::new(egui::RichText::new("↺ Вернуть оригинальную озвучку (Сток)").size(12.5).strong().color(text_main))
                            .fill(bg_elem)
                            .rounding(7.0)
                            .min_size(egui::vec2(ui.available_width(), 34.0));
                        if ui.add_enabled(!self.is_busy, stock_btn).clicked() {
                            self.restore_stock();
                        }

                        ui.add_space(7.0);
                        ui.horizontal(|ui| {
                            let half_w = (ui.available_width() - 8.0) * 0.5;
                            let rev_btn = egui::Button::new(egui::RichText::new("⭐ Отзывы и прайс").size(12.5).strong().color(text_main))
                                .fill(bg_elem)
                                .rounding(7.0)
                                .min_size(egui::vec2(half_w, 34.0));
                            if ui.add(rev_btn).clicked() {
                                open_url(&self.ad_config.reviews_url);
                            }
                            let launch_txt = if self.is_eu() { "▶ Запустить WoT Blitz" } else { "▶ Запустить Tanks Blitz" };
                            let launch_btn = egui::Button::new(egui::RichText::new(launch_txt).size(12.5).strong().color(text_main))
                                .fill(bg_elem)
                                .rounding(7.0)
                                .min_size(egui::vec2(half_w, 34.0));
                            if ui.add(launch_btn).clicked() {
                                self.launch_game();
                            }
                        });
                    });
                });
            });
        });
    }
}

fn find_dvpl_in_dir(dir: &Path) -> Option<PathBuf> {
    let direct = dir.join("voiceover_crew.bnk.dvpl");
    if direct.exists() {
        return Some(direct);
    }
    if let Ok(entries) = fs::read_dir(dir) {
        for e in entries.flatten() {
            let p = e.path();
            if p.is_dir() {
                if let Some(found) = find_dvpl_in_dir(&p) {
                    return Some(found);
                }
            }
        }
    }
    None
}

fn compute_sha256(path: &Path) -> String {
    fs::read(path).map(|b| hash_bytes(&b)).unwrap_or_default()
}

fn hash_bytes(bytes: &[u8]) -> String {
    let mut hasher = Sha256::new();
    hasher.update(bytes);
    hex::encode(hasher.finalize())
}

fn sanitize_filename(name: &str) -> String {
    let invalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];
    name.trim().chars().filter(|c| !invalid.contains(c)).collect::<String>().trim().to_string()
}

fn parse_hex_color(hex: &str) -> egui::Color32 {
    let clean = hex.trim().trim_start_matches('#');
    if clean.len() == 6 {
        if let (Ok(r), Ok(g), Ok(b)) = (
            u8::from_str_radix(&clean[0..2], 16),
            u8::from_str_radix(&clean[2..4], 16),
            u8::from_str_radix(&clean[4..6], 16),
        ) {
            return egui::Color32::from_rgb(r, g, b);
        }
    }
    egui::Color32::from_rgb(255, 140, 0)
}

fn is_newer_version(remote: &str, local: &str) -> bool {
    let parse = |s: &str| -> Vec<u32> {
        s.trim().trim_start_matches('v').split('.').filter_map(|p| p.parse::<u32>().ok()).collect()
    };
    parse(remote) > parse(local)
}

fn auto_detect_game_path_by_region(want_eu: bool) -> Option<String> {
    let matches_region = |p: &Path| -> bool {
        let s = p.to_string_lossy().to_lowercase();
        let is_eu_path = s.contains("wot blitz") || s.contains("wotblitz") || s.contains("world of tanks blitz") || s.contains("wargaming");
        if want_eu { is_eu_path } else { !is_eu_path }
    };

    let check_root = |root: &Path| -> Option<String> {
        let data = if root.file_name().and_then(|n| n.to_str()).map(|s| s.eq_ignore_ascii_case("Data")).unwrap_or(false) {
            root.to_path_buf()
        } else {
            root.join("Data")
        };
        if data.join("WwiseSound").exists() && matches_region(&data) {
            Some(data.to_string_lossy().to_string())
        } else {
            None
        }
    };

    // 1. Поиск в реестре Windows (Steam, Wargaming Game Center, Lesta Game Center)
    let reg_roots = [
        (winreg::enums::HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        (winreg::enums::HKEY_LOCAL_MACHINE, r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (winreg::enums::HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
    ];
    for (hive, subkey) in reg_roots {
        if let Ok(key) = winreg::RegKey::predef(hive).open_subkey(subkey) {
            for sub in key.enum_keys().flatten() {
                if let Ok(sk) = key.open_subkey(&sub) {
                    let name: String = sk.get_value("DisplayName").unwrap_or_default();
                    let loc: String = sk.get_value("InstallLocation").unwrap_or_default();
                    let icon: String = sk.get_value("DisplayIcon").unwrap_or_default();
                    if name.to_lowercase().contains("blitz") || loc.to_lowercase().contains("blitz") {
                        if !loc.is_empty() {
                            if let Some(found) = check_root(Path::new(loc.trim_matches('"'))) {
                                return Some(found);
                            }
                        }
                        if !icon.is_empty() {
                            let clean_icon = icon.split(',').next().unwrap_or("").trim().trim_matches('"');
                            if let Some(parent) = Path::new(clean_icon).parent() {
                                if let Some(found) = check_root(parent) {
                                    return Some(found);
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    // 2. Поиск по всем дискам C:\ .. Z:\
    for letter in b'C'..=b'Z' {
        let drive = format!("{}:\\", letter as char);
        let drive_path = Path::new(&drive);
        if !drive_path.exists() {
            continue;
        }
        let folders: &[&str] = if want_eu {
            &[
                "WoT Blitz",
                "World of Tanks Blitz",
                "Wargaming.net\\WoT Blitz",
                "Games\\WoT Blitz",
                "Games\\World of Tanks Blitz",
                "Program Files (x86)\\Steam\\steamapps\\common\\World of Tanks Blitz",
                "SteamLibrary\\steamapps\\common\\World of Tanks Blitz",
                "Steam\\steamapps\\common\\World of Tanks Blitz",
            ]
        } else {
            &[
                "Tanks_Blitz",
                "Tanks Blitz",
                "Lesta\\Tanks Blitz",
                "Games\\Tanks_Blitz",
                "Games\\Tanks Blitz",
                "Program Files (x86)\\Steam\\steamapps\\common\\Tanks Blitz",
                "SteamLibrary\\steamapps\\common\\Tanks Blitz",
                "Steam\\steamapps\\common\\Tanks Blitz",
            ]
        };
        for folder in folders {
            if let Some(found) = check_root(&drive_path.join(folder)) {
                return Some(found);
            }
        }
    }
    None
}


fn load_app_icon() -> Option<egui::IconData> {
    let img = image::load_from_memory(APP_ICON_BYTES).ok()?.into_rgba8();
    let (w, h) = img.dimensions();
    Some(egui::IconData {
        rgba: img.into_raw(),
        width: w,
        height: h,
    })
}

fn setup_windows_fonts(ctx: &egui::Context) {
    let mut fonts = egui::FontDefinitions::empty();
    // Основной мягкий шрифт Segoe UI
    if let Ok(segoe) = fs::read(r"C:\Windows\Fonts\segoeui.ttf") {
        let mut fd = egui::FontData::from_owned(segoe);
        fd.tweak.scale = 1.0;
        fonts.font_data.insert("segoe".to_owned(), fd.into());
        fonts.families.entry(egui::FontFamily::Proportional).or_default().push("segoe".to_owned());
        fonts.families.entry(egui::FontFamily::Monospace).or_default().push("segoe".to_owned());
    }
    if let Ok(sym) = fs::read(r"C:\Windows\Fonts\seguisym.ttf") {
        fonts.font_data.insert("sym".to_owned(), egui::FontData::from_owned(sym).into());
        fonts.families.entry(egui::FontFamily::Proportional).or_default().push("sym".to_owned());
    }
    ctx.set_fonts(fonts);

    // Чуть увеличиваем скругления и отступы кнопок глобально, чтобы UI выглядел мягче
    let mut style = (*ctx.style()).clone();
    style.spacing.button_padding = egui::vec2(10.0, 5.0);
    style.visuals.widgets.inactive.rounding = egui::Rounding::same(8.0);
    style.visuals.widgets.hovered.rounding = egui::Rounding::same(8.0);
    style.visuals.widgets.active.rounding = egui::Rounding::same(8.0);
    ctx.set_style(style);
}

fn open_url(url: &str) {
    let clean = url.trim();
    if !clean.is_empty() {
        let _ = open::that(clean);
    }
}

fn download_with_progress(url: &str, tx: &Sender<BgEvent>, ctx: &egui::Context) -> Result<Vec<u8>, String> {
    use std::io::Read;
    let mut resp = reqwest::blocking::get(url)
        .and_then(|r| r.error_for_status())
        .map_err(|e| format!("Ошибка сети: {}", e))?;

    let total = resp.content_length().unwrap_or(0);
    let mut buf = Vec::with_capacity(if total > 0 { total as usize } else { 65536 });
    let mut chunk = [0u8; 8192];
    let mut downloaded: u64 = 0;

    let _ = tx.send(BgEvent::DownloadProgress(0.0));
    ctx.request_repaint();

    loop {
        let n = resp.read(&mut chunk).map_err(|e| format!("Ошибка чтения: {}", e))?;
        if n == 0 {
            break;
        }
        buf.extend_from_slice(&chunk[..n]);
        downloaded += n as u64;
        if total > 0 {
            let p = (downloaded as f32 / total as f32).clamp(0.0, 1.0);
            let _ = tx.send(BgEvent::DownloadProgress(p));
            ctx.request_repaint();
        }
    }

    let _ = tx.send(BgEvent::DownloadProgress(1.0));
    ctx.request_repaint();
    Ok(buf)
}

fn load_texture_from_bytes(ctx: &egui::Context, name: &str, bytes: &[u8]) -> Option<egui::TextureHandle> {
    let img = image::load_from_memory(bytes).ok()?.into_rgba8();
    let size = [img.width() as usize, img.height() as usize];
    let color_image = egui::ColorImage::from_rgba_unmultiplied(size, img.as_raw());
    Some(ctx.load_texture(name, color_image, egui::TextureOptions::LINEAR))
}

fn paint_cover_texture(painter: &egui::Painter, tex: &egui::TextureHandle, rect: egui::Rect, rounding: f32, tint: egui::Color32) {
    let tex_size = tex.size_vec2();
    if tex_size.x <= 0.0 || tex_size.y <= 0.0 || rect.width() <= 0.0 || rect.height() <= 0.0 {
        return;
    }
    let tex_aspect = tex_size.x / tex_size.y;
    let rect_aspect = rect.width() / rect.height();
    let uv = if tex_aspect > rect_aspect {
        let scale = rect_aspect / tex_aspect;
        let offset = (1.0 - scale) * 0.5;
        egui::Rect::from_min_max(egui::pos2(offset, 0.0), egui::pos2(1.0 - offset, 1.0))
    } else {
        let scale = tex_aspect / rect_aspect;
        let offset = (1.0 - scale) * 0.5;
        egui::Rect::from_min_max(egui::pos2(0.0, offset), egui::pos2(1.0, 1.0 - offset))
    };
    let mut mesh = egui::Mesh::with_texture(tex.id());
    mesh.add_rect_with_uv(rect, uv, tint);
    painter.with_clip_rect(rect).add(egui::Shape::mesh(mesh));
    let _ = rounding;
}

fn parse_yoomoney_percent(html: &str) -> Option<u8> {
    // Ищем значения collectedAmount / targetAmount или value / max в разметке YooMoney
    let extract_num = |key: &str| -> Option<f64> {
        let idx = html.find(key)?;
        let slice = &html[idx + key.len()..];
        let digits: String = slice
            .chars()
            .skip_while(|c| !c.is_ascii_digit())
            .take_while(|c| c.is_ascii_digit() || *c == '.' || *c == ',')
            .map(|c| if c == ',' { '.' } else { c })
            .collect();
        digits.parse::<f64>().ok()
    };

    if let (Some(collected), Some(target)) = (
        extract_num("\"collectedAmount\":").or_else(|| extract_num("\"amount\":")),
        extract_num("\"targetAmount\":").or_else(|| extract_num("\"goal\":")),
    ) {
        if target > 0.0 {
            return Some(((collected / target) * 100.0).round().clamp(0.0, 100.0) as u8);
        }
    }
    None
}

fn main() -> eframe::Result<()> {
        let mut viewport = egui::ViewportBuilder::default()
        .with_decorations(false)
        .with_inner_size([880.0, 655.0])
        .with_min_inner_size([820.0, 635.0]);
    if let Some(icon) = load_app_icon() {
        viewport = viewport.with_icon(icon);
    }
    let options = eframe::NativeOptions {
        viewport,
        ..Default::default()
    };
    eframe::run_native(
        "Blitz Voice Manager",
        options,
        Box::new(|cc| {
            setup_windows_fonts(&cc.egui_ctx);
            Ok(Box::new(BlitzVoiceApp::new(cc)))
        }),
    )
}


