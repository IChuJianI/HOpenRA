import { abilityAccessCtrl, bundleManager, common } from '@kit.AbilityKit';
import { pasteboard } from '@kit.BasicServicesKit';
import { zlib } from '@kit.BasicServicesKit';
import { fileIo as fs, picker } from '@kit.CoreFileKit';
import { promptAction, display, window } from '@kit.ArkUI';
import { hilog } from '@kit.PerformanceAnalysisKit';
import { i18n } from '@kit.LocalizationKit';
import { startEngine, stopEngine, getStatus, postKey, postMouse, postMouseMove, postScroll, postSurfaceResize, setPointerVisible, setCursorWindowId, setWindowOrigin, resetCursor } from 'libentry.so';

const DOMAIN = 0x0F0F;
const MODS_ARCHIVE = 'openra-mods.zip';
const CONTENT_ARCHIVE = 'ra-content.zip';
const GLSL_ARCHIVE = 'openra-glsl.zip';
const LANGUAGE_ARCHIVE = 'zh-lang.zip';
const MIX_DATABASE = 'global-mix-database.dat';
const MUSIC_ARCHIVE = 'scores.mix';
const MUSIC_ARCHIVE_CSC = 'cscores.mix';
const ENGINE_VERSION = 'bleed-ohos-p1-r61';
// The in-game content manager exchanges import requests with this page
// through files in the support directory, because the HAP sandbox cannot
// hand a callback from the native engine to ArkTS.
const IMPORT_STAGE_DIR = '.content-import';
const IMPORT_REQUEST_FILE = '.content-import.request';
const IMPORT_RESULT_FILE = '.content-import.result';
// Mix names that the RA mod actually mounts; anything else would sit in the
// content folder unused, so it is rejected at import time.
const KNOWN_MIXES: string[] = [
  'allies.mix', 'conquer.mix', 'interior.mix', 'lores.mix', 'hires.mix', 'local.mix',
  'russian.mix', 'snow.mix', 'sounds.mix', 'speech.mix', 'temperat.mix', 'general.mix',
  'scores.mix', 'cscores.mix', 'movies.mix', 'movies1.mix', 'movies2.mix',
  'expand2.mix', 'hires1.mix', 'lores1.mix', 'desert.mix'
];
const EXEC_MEMORY_PERMISSION = 'ohos.permission.kernel.EXEMPT_ANONYMOUS_EXECUTABLE_MEMORY';
// A mouse wheel detent arrives as roughly 15 vp on the vertical axis, while
// touchpads stream small deltas. Both are accumulated into whole engine ticks.
const WHEEL_NOTCH = 15;
const WHEEL_TAIL = 3;
const WHEEL_MAX_TICKS = 3;
const ENGINE_EXIT_MARKER = 'managed: PalOpenRAStart returned';
const KEYCODE_F10 = 2099;
const SURFACE_ID = 'game_surface';

class GameSurfaceController extends XComponentController {
  created: (surfaceId: string) => void = (surfaceId: string): void => {};
  destroyed: (surfaceId: string) => void = (surfaceId: string): void => {};
  changed: (width: number, height: number) => void = (width: number, height: number): void => {};

  onSurfaceCreated(surfaceId: string): void {
    this.created(surfaceId);
  }

  onSurfaceDestroyed(surfaceId: string): void {
    this.destroyed(surfaceId);
  }

  onSurfaceChanged(surfaceId: string, rect: SurfaceRect): void {
    this.changed(rect.surfaceWidth, rect.surfaceHeight);
  }
}

@Entry
@Component
struct Index {
  private controller: GameSurfaceController = new GameSurfaceController();
  private pollTimer: number = -1;
  private importWatchTimer: number = -1;
  private runtimeReady: boolean = false;
  private started: boolean = false;
  private dotnetRoot: string = '';
  private supportDir: string = '';
  private mainWindow: window.Window | null = null;
  private abilityContext: common.UIAbilityContext | null = null;
  private focusRetryA: number = -1;
  private focusRetryB: number = -1;
  private f10Held: boolean = false;
  private lastMouseButton: number = 0;
  private scrollAccY: number = 0;
  private scrollAccX: number = 0;

  @State panelOpen: boolean = false;
  @State phase: string = '准备中…';
  @State statusText: string = '';
  @State engineLog: string = '';
  @State graphicsLog: string = '';
  @State engineError: string = '';
  @State errorText: string = '';
  @State surfaceId: string = '';
  @State windowInfo: string = '';
  @State permLine: string = '';
  private importing: boolean = false;

  aboutToAppear(): void {
    this.updatePermissionLine();
    this.controller.created = (surfaceId: string): void => {
      hilog.info(DOMAIN, 'OpenRA', 'surface created %{public}s', surfaceId);
      this.surfaceId = surfaceId;
      this.tryStart();
    };
    this.controller.destroyed = (surfaceId: string): void => {
      hilog.info(DOMAIN, 'OpenRA', 'surface destroyed %{public}s', surfaceId);
      this.surfaceId = '';
      this.started = false;
      stopEngine();
      resetCursor();
      this.applyPointerVisibility();
    };
    this.controller.changed = (width: number, height: number): void => {
      hilog.info(DOMAIN, 'OpenRA', 'surface changed %{public}dx%{public}d', width, height);
      this.windowInfo = this.windowInfo + ' surface ' + width + 'x' + height;
      postSurfaceResize(width, height);
    };
    this.prepare();
    this.pollTimer = setInterval(() => {
      this.refresh();
    }, 800);
    this.importWatchTimer = setInterval(() => {
      this.checkImportRequest();
    }, 400);
  }

  aboutToDisappear(): void {
    if (this.pollTimer >= 0) {
      clearInterval(this.pollTimer);
      this.pollTimer = -1;
    }
    if (this.importWatchTimer >= 0) {
      clearInterval(this.importWatchTimer);
      this.importWatchTimer = -1;
    }
    if (this.focusRetryA >= 0) {
      clearTimeout(this.focusRetryA);
      this.focusRetryA = -1;
    }
    if (this.focusRetryB >= 0) {
      clearTimeout(this.focusRetryB);
      this.focusRetryB = -1;
    }
    // Never leave the system pointer hidden for the rest of the session.
    try {
      setPointerVisible(true);
      resetCursor();
    } catch (e) {
      // The native library may already be unloading.
    }
  }

  private updatePermissionLine(): void {
    try {
      const info = bundleManager.getBundleInfoForSelfSync(bundleManager.BundleFlag.GET_BUNDLE_INFO_WITH_APPLICATION);
      const status = abilityAccessCtrl.createAtManager().checkAccessTokenSync(info.appInfo.accessTokenId, EXEC_MEMORY_PERMISSION);
      const granted = status === abilityAccessCtrl.GrantStatus.PERMISSION_GRANTED;
      this.permLine = 'anon exec memory: ' + (granted ? 'granted' : 'DENIED (' + status + ')');
    } catch (e) {
      this.permLine = 'anon exec memory: check failed ' + (e as Error).message;
    }
    hilog.info(DOMAIN, 'OpenRA', '%{public}s', this.permLine);
  }

  private async prepare(): Promise<void> {
    try {
      const context = this.getUIContext().getHostContext() as common.UIAbilityContext;
      this.abilityContext = context;
      const baseDir = context.filesDir;
      this.dotnetRoot = baseDir + '/dotnet';
      this.supportDir = baseDir + '/openra-support';
      this.ensureDir(this.supportDir);
      await this.setupWindow(context);
      this.phase = '解包模组与语言数据…';
      await this.extractMods(context);
      this.phase = '解包 RA 内容包…';
      await this.extractContent(context);
      this.phase = '解包着色器…';
      await this.extractGlsl(context);
      this.ensureMixDatabase(context);
      this.ensureMusic(context);
      this.ensureVersionFile();
      this.ensureAuthors(context);
      this.ensureLegalFiles(context);
      this.runtimeReady = true;
      this.errorText = '';
      this.phase = '等待画面';
      this.tryStart();
    } catch (e) {
      const err = e as Error;
      const step = this.phase === '' ? '准备' : this.phase;
      this.errorText = '初始化失败[' + step + ']: ' + err.message;
      hilog.error(DOMAIN, 'OpenRA', 'prepare failed at %{public}s: %{public}s', step, err.message);
    }
  }

  private async setupWindow(context: common.UIAbilityContext): Promise<void> {
    try {
      const win = await window.getLastWindow(context);
      this.mainWindow = win;
      const before = win.getWindowProperties().windowRect;
      this.windowInfo = '窗口 ' + before.width + 'x' + before.height;
      try {
        const id = win.getWindowProperties().id;
        setCursorWindowId(id);
        this.windowInfo += ' id ' + id;
      } catch (e) {
        const err = e as Error;
        this.windowInfo += ' | 窗口 id 获取失败: ' + err.message;
      }
      try {
        await win.setWindowLayoutFullScreen(true);
      } catch (e) {
        const err = e as Error;
        this.windowInfo += ' | 沉浸布局失败: ' + err.message;
      }
      // Esc is the system's own "leave immersive" shortcut, so there must be no
      // windowed mode to fall back to (module.json5 declares the same).
      try {
        await win.setSupportedWindowModes([bundleManager.SupportWindowMode.FULL_SCREEN]);
      } catch (e) {
        const err = e as Error;
        this.windowInfo += ' | 全屏锁定失败: ' + err.message;
      }
      try {
        win.on('windowStatusChange', (status: window.WindowStatusType) => {
          if (status === window.WindowStatusType.FLOATING) {
            this.enterFullScreen(win);
          }
        });
      } catch (e) {
        const err = e as Error;
        this.windowInfo += ' | 状态监听失败: ' + err.message;
      }
      // A system overlay can take component focus away without ArkUI giving it
      // back, and the surface stops receiving keys while unfocused.
      try {
        win.on('windowEvent', (event: window.WindowEventType) => {
          if (event === window.WindowEventType.WINDOW_ACTIVE) {
            this.focusSurfaceSoon();
          }
        });
      } catch (e) {
        const err = e as Error;
        this.windowInfo += ' | 激活监听失败: ' + err.message;
      }
      await this.enterFullScreen(win);
      const after = win.getWindowProperties().windowRect;
      this.publishWindowOrigin(after);
      this.windowInfo += ' → ' + after.width + 'x' + after.height;
      hilog.info(DOMAIN, 'OpenRA', 'window %{public}s', this.windowInfo);
    } catch (e) {
      const err = e as Error;
      this.windowInfo = '窗口设置失败: ' + err.message;
      hilog.error(DOMAIN, 'OpenRA', 'window setup failed: %{public}s', err.message);
    }
  }

  // The title bar and the dock never surface over the game: dragging the map to
  // the top or bottom hot zone must not pop them in, so disable both hovers.
  private async enterFullScreen(win: window.Window): Promise<void> {
    try {
      await win.maximize(window.MaximizePresentation.ENTER_IMMERSIVE_DISABLE_TITLE_AND_DOCK_HOVER);
    } catch (e) {
      const err = e as Error;
      this.windowInfo += ' | 沉浸最大化失败: ' + err.message;
      try {
        await win.maximize(window.MaximizePresentation.ENTER_IMMERSIVE);
      } catch (e2) {
        const err2 = e2 as Error;
        this.windowInfo += ' | 最大化失败: ' + err2.message;
      }
    }
    try {
      await win.setTitleAndDockHoverShown(false, false);
    } catch (e) {
      const err = e as Error;
      this.windowInfo += ' | 悬停禁用失败: ' + err.message;
    }
    this.focusSurfaceSoon();
  }

  private focusSurfaceNow(): void {
    try {
      focusControl.requestFocus(SURFACE_ID);
    } catch (e) {
      // The component tree may not be ready yet; the retries below cover that.
    }
  }

  private focusSurfaceSoon(): void {
    this.focusSurfaceNow();
    if (this.focusRetryA >= 0) {
      clearTimeout(this.focusRetryA);
    }
    if (this.focusRetryB >= 0) {
      clearTimeout(this.focusRetryB);
    }
    this.focusRetryA = setTimeout(() => {
      this.focusRetryA = -1;
      this.focusSurfaceNow();
    }, 150);
    this.focusRetryB = setTimeout(() => {
      this.focusRetryB = -1;
      this.focusSurfaceNow();
    }, 500);
  }

  // The native layer installs the RA cursor art on the pointer plane; the raw
  // system arrow is only wanted when the diagnostics panel is usable.
  private applyPointerVisibility(): void {
    const showSystemPointer = !this.started || this.panelOpen;
    try {
      setPointerVisible(showSystemPointer);
    } catch (e) {
      const err = e as Error;
      hilog.warn(DOMAIN, 'OpenRA', 'pointer visibility failed: %{public}s', err.message);
    }
  }

  private togglePanel(): void {
    this.panelOpen = !this.panelOpen;
    this.applyPointerVisibility();
  }

  private ensureDir(path: string): void {
    if (!fs.accessSync(path)) {
      fs.mkdirSync(path, true);
    }
  }

  private async extractMods(context: common.UIAbilityContext): Promise<void> {
    const modsDir = this.supportDir + '/mods';
    const markerPath = modsDir + '/.v-' + ENGINE_VERSION;
    if (fs.accessSync(modsDir + '/ra/mod.yaml') && fs.accessSync(markerPath)) {
      return;
    }

    // A new engine version may ship changed mod data, so rebuild the tree.
    if (fs.accessSync(modsDir)) {
      fs.rmdirSync(modsDir);
    }
    this.ensureDir(modsDir);

    await this.unpackRawfile(context, MODS_ARCHIVE, 'mods.zip', modsDir);
    await this.unpackRawfile(context, LANGUAGE_ARCHIVE, 'lang.zip', modsDir);

    const marker = fs.openSync(markerPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    fs.closeSync(marker);
  }

  private async unpackRawfile(context: common.UIAbilityContext, archive: string, fileName: string, targetDir: string): Promise<void> {
    const zipPath = this.supportDir + '/' + fileName;
    const content = context.resourceManager.getRawFileContentSync(archive);
    const file = fs.openSync(zipPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, content.buffer as ArrayBuffer);
    } finally {
      fs.closeSync(file);
    }

    await zlib.decompressFile(zipPath, targetDir);
    fs.unlinkSync(zipPath);
  }

  private async extractContent(context: common.UIAbilityContext): Promise<void> {
    const contentDir = this.supportDir + '/Content/ra/v2';
    if (fs.accessSync(contentDir + '/conquer.mix')) {
      return;
    }

    this.ensureDir(contentDir);
    const zipPath = this.supportDir + '/content.zip';
    const content = context.resourceManager.getRawFileContentSync(CONTENT_ARCHIVE);
    const file = fs.openSync(zipPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, content.buffer as ArrayBuffer);
    } finally {
      fs.closeSync(file);
    }

    await zlib.decompressFile(zipPath, contentDir);
    fs.unlinkSync(zipPath);
  }

  private async extractGlsl(context: common.UIAbilityContext): Promise<void> {
    if (fs.accessSync(this.supportDir + '/glsl/combined.vert')) {
      return;
    }

    const zipPath = this.supportDir + '/glsl.zip';
    const content = context.resourceManager.getRawFileContentSync(GLSL_ARCHIVE);
    const file = fs.openSync(zipPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, content.buffer as ArrayBuffer);
    } finally {
      fs.closeSync(file);
    }

    await zlib.decompressFile(zipPath, this.supportDir);
    fs.unlinkSync(zipPath);
  }

  private ensureMixDatabase(context: common.UIAbilityContext): void {
    const dbPath = this.supportDir + '/global mix database.dat';
    if (fs.accessSync(dbPath)) {
      return;
    }
    const content = context.resourceManager.getRawFileContentSync(MIX_DATABASE);
    const file = fs.openSync(dbPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, content.buffer as ArrayBuffer);
    } finally {
      fs.closeSync(file);
    }
  }

  // The free quick install package ships no music; the score mixes are optional
  // and only bundled when the rawfile is present at build time.
  private ensureMusic(context: common.UIAbilityContext): void {
    this.copyMusicArchive(context, MUSIC_ARCHIVE);
    this.copyMusicArchive(context, MUSIC_ARCHIVE_CSC);
  }

  private copyMusicArchive(context: common.UIAbilityContext, name: string): void {
    const target = this.supportDir + '/Content/ra/v2/' + name;
    if (fs.accessSync(target)) {
      return;
    }
    let content: Uint8Array | null = null;
    try {
      content = context.resourceManager.getRawFileContentSync(name);
    } catch (e) {
      return;
    }
    if (content === null || content.length === 0) {
      return;
    }
    const file = fs.openSync(target, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, content.buffer as ArrayBuffer);
    } finally {
      fs.closeSync(file);
    }
  }

  // The in-game content manager writes this request file; the picker itself
  // has to run here because only the ArkTS side can open the system dialog.
  private checkImportRequest(): void {
    if (this.supportDir === '' || this.importing) {
      return;
    }
    const request = this.supportDir + '/' + IMPORT_REQUEST_FILE;
    if (!fs.accessSync(request)) {
      return;
    }
    try {
      fs.unlinkSync(request);
    } catch (e) {
      return;
    }
    this.openImportPicker();
  }

  private async openImportPicker(): Promise<void> {
    this.importing = true;
    try {
      const hostContext = this.getUIContext().getHostContext();
      if (hostContext === undefined) {
        this.writeImportResult('ERR\n无法获取窗口上下文');
        return;
      }
      const documentPicker = new picker.DocumentViewPicker(hostContext);
      const options = new picker.DocumentSelectOptions();
      options.maxSelectNumber = 1;
      options.selectMode = picker.DocumentSelectMode.FILE;
      options.fileSuffixFilters = ['OpenRA 数据|.mix,.vqa,.aud', '全部文件|.*'];
      const uris = await documentPicker.select(options);
      if (uris.length === 0) {
        this.writeImportResult('CANCEL');
        return;
      }
      const uri = uris[0];
      const original = this.fileNameOf(uri);
      if (original === '') {
        this.writeImportResult('ERR\n无法读取所选文件名');
        return;
      }
      // The engine mounts lowercase names only, and the device filesystem is
      // case-sensitive, so store every import lowercased.
      const name = original.toLowerCase();
      if (!this.isSupportedImport(name)) {
        this.writeImportResult('ERR\n不支持的文件：' + original);
        return;
      }
      const importDir = this.supportDir + '/' + IMPORT_STAGE_DIR;
      this.ensureDir(importDir);
      this.clearImportStage(importDir);
      const src = fs.openSync(uri, fs.OpenMode.READ_ONLY);
      const dst = fs.openSync(importDir + '/' + name, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
      try {
        await fs.copyFile(src.fd, dst.fd);
      } finally {
        fs.closeSync(src);
        fs.closeSync(dst);
      }
      hilog.info(DOMAIN, 'OpenRA', 'import staged %{public}s', name);
      this.writeImportResult('OK\n' + name);
    } catch (e) {
      const err = e as Error;
      hilog.error(DOMAIN, 'OpenRA', 'import failed: %{public}s', err.message);
      this.writeImportResult('ERR\n' + err.message.replace(/\n/g, ' '));
    } finally {
      this.importing = false;
    }
  }

  private clearImportStage(dir: string): void {
    try {
      const names = fs.listFileSync(dir);
      for (const name of names) {
        try {
          fs.unlinkSync(dir + '/' + name);
        } catch (e) {
        }
      }
    } catch (e) {
    }
  }

  // Written through a temporary file so the engine never reads a partial result.
  private writeImportResult(text: string): void {
    const target = this.supportDir + '/' + IMPORT_RESULT_FILE;
    const temp = target + '.tmp';
    try {
      const file = fs.openSync(temp, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
      try {
        fs.writeSync(file.fd, text);
      } finally {
        fs.closeSync(file);
      }
      if (fs.accessSync(target)) {
        fs.unlinkSync(target);
      }
      fs.renameSync(temp, target);
    } catch (e) {
      hilog.error(DOMAIN, 'OpenRA', 'write import result failed: %{public}s', (e as Error).message);
    }
  }

  private fileNameOf(uri: string): string {
    let name = uri.substring(uri.lastIndexOf('/') + 1);
    const query = name.indexOf('?');
    if (query >= 0) {
      name = name.substring(0, query);
    }
    try {
      return decodeURIComponent(name);
    } catch (e) {
      return name;
    }
  }

  private isSupportedImport(name: string): boolean {
    if (name.endsWith('.vqa') || name.endsWith('.aud')) {
      return true;
    }
    for (const known of KNOWN_MIXES) {
      if (known === name) {
        return true;
      }
    }
    return false;
  }

  private ensureVersionFile(): void {
    const versionPath = this.supportDir + '/VERSION';
    const file = fs.openSync(versionPath, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
    try {
      fs.writeSync(file.fd, ENGINE_VERSION);
    } finally {
      fs.closeSync(file);
    }
  }

  // The credits window reads ^EngineDir|AUTHORS, and EngineDir is supportDir.
  private ensureAuthors(context: common.UIAbilityContext): void {
    this.copyRawfile(context, 'AUTHORS', this.supportDir + '/AUTHORS');
  }

  // The in-game licence window reads these from EngineDir (supportDir).
  private ensureLegalFiles(context: common.UIAbilityContext): void {
    this.copyRawfile(context, 'THIRD_PARTY_NOTICES.txt', this.supportDir + '/THIRD_PARTY_NOTICES.txt');
    this.copyRawfile(context, 'THIRD_PARTY_LICENSES.txt', this.supportDir + '/THIRD_PARTY_LICENSES.txt');
    this.copyRawfile(context, 'COPYING', this.supportDir + '/COPYING');
  }

  private copyRawfile(context: common.UIAbilityContext, name: string, target: string): void {
    try {
      const content = context.resourceManager.getRawFileContentSync(name);
      const file = fs.openSync(target, fs.OpenMode.CREATE | fs.OpenMode.WRITE_ONLY | fs.OpenMode.TRUNC);
      try {
        fs.writeSync(file.fd, content.buffer as ArrayBuffer);
      } finally {
        fs.closeSync(file);
      }
    } catch (e) {
      hilog.warn(DOMAIN, 'OpenRA', name + ' copy failed: %{public}s', (e as Error).message);
    }
  }

  // Clicks are anchored to the system pointer, which reports screen pixels, so
  // the window origin has to be subtracted before the engine sees them.
  private publishWindowOrigin(rect: window.Rect): void {
    try {
      setWindowOrigin(rect.left, rect.top);
    } catch (e) {
    }
  }

  // The ArkUI vp-to-px ratio of this window, measured by the framework itself.
  // It matches display.densityPixels on normal systems; measuring it keeps the
  // engine's layout and the mouse coordinates consistent if they ever diverge.
  private measuredUiScale(): number {
    const win = this.mainWindow;
    if (!win) {
      return 0;
    }
    try {
      const rect = win.getWindowProperties().windowRect;
      const vpWidth = this.getUIContext().px2vp(rect.width);
      if (rect.width > 1 && vpWidth > 1) {
        return rect.width / vpWidth;
      }
    } catch (e) {
    }
    return 0;
  }

  private tryStart(): void {
    if (this.started || !this.runtimeReady || this.surfaceId === '') {
      return;
    }
    this.started = true;
    let scale = 1.0;
    try {
      scale = display.getDefaultDisplaySync().densityPixels;
    } catch (e) {
      hilog.warn(DOMAIN, 'OpenRA', 'density query failed, using 1.0');
    }
    const measured = this.measuredUiScale();
    if (measured > 0.5 && measured < 4) {
      scale = measured;
    }
    // Only used to seed the language on the very first launch; afterwards the
    // in-game setting decides.
    let seedLanguage = 'en';
    try {
      if (i18n.System.getSystemLanguage().toLowerCase().startsWith('zh')) {
        seedLanguage = 'zh-CN';
      }
    } catch (e) {
      hilog.warn(DOMAIN, 'OpenRA', 'system language query failed, using en');
    }
    const rc: number = startEngine(this.surfaceId, this.dotnetRoot, this.supportDir, scale, seedLanguage);
    if (rc !== 0) {
      this.started = false;
    }
    this.phase = '引擎启动请求 rc=' + rc;
    this.applyPointerVisibility();
  }

  private refresh(): void {
    if (this.mainWindow) {
      try {
        this.publishWindowOrigin(this.mainWindow.getWindowProperties().windowRect);
      } catch (e) {
      }
    }
    this.statusText = getStatus();
    // The managed engine exits back into the host thread when the game is quit.
    // A zero return code means the player chose Exit, so the ability ends itself
    // to close the window and get back to the desktop; a non-zero code is a
    // failure and keeps the app up so the diagnostics panel can copy the log.
    if (this.started && this.statusText.indexOf(ENGINE_EXIT_MARKER) >= 0) {
      this.started = false;
      resetCursor();
      this.applyPointerVisibility();
      const rc = this.engineExitStatus();
      if (rc === 0) {
        this.phase = '已退出，正在关闭';
        this.terminateToDesktop();
      } else {
        this.phase = '引擎异常退出 rc=' + rc + '，可复制日志';
      }
    }
    try {
      const text = fs.readTextSync(this.supportDir + '/engine.log');
      this.engineLog = text.length > 40000 ? text.substring(text.length - 40000) : text;
      const fatal = text.lastIndexOf('FATAL ');
      if (fatal >= 0) {
        const lineEnd = text.indexOf('\n', fatal);
        this.engineError = text.substring(fatal, lineEnd > 0 ? lineEnd : text.length);
      } else {
        this.engineError = '';
      }
    } catch (e) {
      this.engineLog = '';
    }
    // Log channels write into <support>/Logs; keep a fallback for older builds
    // that put graphics.log at the support directory root.
    let graphics = '';
    try {
      graphics = fs.readTextSync(this.supportDir + '/Logs/graphics.log');
    } catch (e) {
      try {
        graphics = fs.readTextSync(this.supportDir + '/graphics.log');
      } catch (e2) {
        graphics = '';
      }
    }
    this.graphicsLog = graphics.length > 12000 ? graphics.substring(graphics.length - 12000) : graphics;
  }

  // The managed entry point returns 0 only for a player-requested quit; fatal
  // errors return 1 after writing FATAL to engine.log.
  private engineExitStatus(): number {
    const at = this.statusText.indexOf(ENGINE_EXIT_MARKER);
    if (at < 0) {
      return -1;
    }
    const rest = this.statusText.substring(at + ENGINE_EXIT_MARKER.length).trim();
    let digits = '';
    for (let i = 0; i < rest.length; i++) {
      const ch = rest.charAt(i);
      if (ch === '-' && digits === '') {
        digits = '-';
      } else if (ch >= '0' && ch <= '9') {
        digits += ch;
      } else {
        break;
      }
    }
    if (digits === '' || digits === '-') {
      return -1;
    }
    return Number.parseInt(digits, 10);
  }

  // The game runs as a full-screen window without a close button, so the quit
  // from the main menu has to end the ability itself to reach the desktop.
  private terminateToDesktop(): void {
    const context = this.abilityContext;
    if (context === null) {
      return;
    }
    context.terminateSelf().catch((err: Error): void => {
      hilog.error(DOMAIN, 'OpenRA', 'terminateSelf failed: %{public}s', err.message);
    });
  }

  private async copyLog(): Promise<void> {
    let lang = '';
    try {
      if (fs.accessSync(this.supportDir + '/settings.yaml')) {
        const lines = fs.readTextSync(this.supportDir + '/settings.yaml').split('\n');
        let found = 'no Language line';
        for (const line of lines) {
          if (line.trim().startsWith('Language:')) {
            found = line.trim();
            break;
          }
        }
        lang = 'settings.yaml: ' + found + '\n';
      } else {
        lang = 'settings.yaml: missing\n';
      }
    } catch (err) {
      lang = 'settings.yaml: error ' + (err as Error).message + '\n';
    }
    lang = lang + 'zh chrome: ' +
      (fs.accessSync(this.supportDir + '/mods/common/fluent/zh-CN/chrome.ftl') ? 'yes' : 'no') + '\n';
    lang = lang + 'zh font: ' +
      (fs.accessSync(this.supportDir + '/mods/common/fonts/NotoSansSC-Regular.ttf') ? 'yes' : 'no') + '\n';

    let text = '== phase ==\n' + this.phase + '\n';
    if (this.windowInfo !== '') {
      text = text + '== window ==\n' + this.windowInfo + '\n';
    }
    if (this.permLine !== '') {
      text = text + '== perm ==\n' + this.permLine + '\n';
    }
    if (this.errorText !== '') {
      text = text + this.errorText + '\n';
    }
    text = text + '== native ==\n' + getStatus() + '== lang ==\n' + lang + '== engine ==\n' +
      this.engineLog + '\n== graphics ==\n' + this.graphicsLog;
    const data = pasteboard.createData(pasteboard.MIMETYPE_TEXT_PLAIN, text);
    await pasteboard.getSystemPasteboard().setData(data);
    promptAction.showToast({ message: '日志已复制到剪贴板' });
  }

  private handleKey(event: KeyEvent): void {
    // F10 toggles the diagnostics panel. The system pointer is hidden while the
    // panel is closed, so this is the only mouse-free way back to it.
    if (event.keyCode === KEYCODE_F10) {
      if (event.type === KeyType.Down && !this.f10Held) {
        this.f10Held = true;
        this.togglePanel();
      } else if (event.type === KeyType.Up) {
        this.f10Held = false;
      }
      return;
    }
    let type = 0;
    if (event.type === KeyType.Down) {
      type = 1;
    } else if (event.type === KeyType.Up) {
      type = 2;
    }
    const mask = this.keyModifierMask(event);
    postKey(type, event.keyCode, mask, this.keyText(event, mask));
  }

  // Modifier bit values match OpenRA's Modifiers enum; 0x100 marks the mask as
  // authoritative so the engine can replace its event-order guess.
  private keyModifierMask(event: KeyEvent): number {
    let mask = 0;
    try {
      if (event.getModifierKeyState?.(['Shift']) === true) {
        mask |= 1;
      }
      if (event.getModifierKeyState?.(['Alt']) === true) {
        mask |= 2;
      }
      if (event.getModifierKeyState?.(['Ctrl']) === true) {
        mask |= 4;
      }
      if (event.metaKey === 1) {
        mask |= 8;
      }
      mask |= 0x100;
    } catch (e) {
      mask = 0;
    }
    return mask;
  }

  // The engine used to rebuild characters from the keycode, which loses
  // Shift/CapsLock and every non-letter key. Prefer the character produced by
  // the compositor and only force letter case when the modifier mask is known.
  private keyText(event: KeyEvent, mask: number): number {
    if ((mask & 0x100) === 0) {
      return 0;
    }
    let text = 0;
    const unicode = event.unicode;
    if (unicode !== undefined && unicode > 0) {
      text = unicode;
    } else if (event.keyText.length === 1) {
      text = event.keyText.charCodeAt(0);
    }
    if (text < 0x20 || text > 0xFFFF || text === 0x7F) {
      return 0;
    }
    if ((text >= 0x41 && text <= 0x5A) || (text >= 0x61 && text <= 0x7A)) {
      const upper = ((mask & 1) !== 0) !== (event.isCapsLockOn === true);
      if (text >= 0x61) {
        text = upper ? text - 0x20 : text;
      } else {
        text = upper ? text : text + 0x20;
      }
    }
    return text;
  }

  private handleMouse(event: MouseEvent): void {
    if (event.action === MouseAction.Move) {
      postMouseMove(event.x, event.y);
      return;
    }
    let action = 0;
    if (event.action === MouseAction.Press) {
      action = 1;
    } else if (event.action === MouseAction.Release) {
      action = 2;
    }
    if (action === 0) {
      return;
    }
    let button = 0;
    if (event.button === MouseButton.Left) {
      button = 1;
    } else if (event.button === MouseButton.Right) {
      button = 2;
    } else if (event.button === MouseButton.Middle) {
      button = 3;
    }
    if (action === 1) {
      if (button === 0) {
        return;
      }
      this.lastMouseButton = button;
    } else if (button === 0) {
      // The engine pairs a release with the press that started it; if the
      // release arrives without naming its button, keep the press's.
      button = this.lastMouseButton;
      this.lastMouseButton = 0;
      if (button === 0) {
        return;
      }
    }
    postMouse(event.x, event.y, button, action);
  }

  private handleAxis(event: AxisEvent): void {
    if (!this.started || this.panelOpen) {
      return;
    }

    // The engine consumes whole wheel ticks (ScrollPanelWidget/zoom), so the
    // per-frame axis deltas are accumulated until a detent or touchpad step
    // is complete.
    this.scrollAccY += event.getVerticalAxisValue();
    this.scrollAccX += event.getHorizontalAxisValue();

    let dy = 0;
    if (Math.abs(this.scrollAccY) >= WHEEL_NOTCH) {
      dy = Math.trunc(this.scrollAccY / WHEEL_NOTCH);
      if (dy > WHEEL_MAX_TICKS) {
        dy = WHEEL_MAX_TICKS;
        this.scrollAccY = 0;
      } else if (dy < -WHEEL_MAX_TICKS) {
        dy = -WHEEL_MAX_TICKS;
        this.scrollAccY = 0;
      } else {
        this.scrollAccY -= dy * WHEEL_NOTCH;
      }
    } else if (Math.abs(this.scrollAccY) >= WHEEL_TAIL) {
      dy = this.scrollAccY > 0 ? 1 : -1;
      this.scrollAccY -= dy * WHEEL_TAIL;
    }

    let dx = 0;
    if (Math.abs(this.scrollAccX) >= WHEEL_NOTCH) {
      dx = Math.trunc(this.scrollAccX / WHEEL_NOTCH);
      if (dx > WHEEL_MAX_TICKS) {
        dx = WHEEL_MAX_TICKS;
        this.scrollAccX = 0;
      } else if (dx < -WHEEL_MAX_TICKS) {
        dx = -WHEEL_MAX_TICKS;
        this.scrollAccX = 0;
      } else {
        this.scrollAccX -= dx * WHEEL_NOTCH;
      }
    } else if (Math.abs(this.scrollAccX) >= WHEEL_TAIL) {
      dx = this.scrollAccX > 0 ? 1 : -1;
      this.scrollAccX -= dx * WHEEL_TAIL;
    }

    if (dx === 0 && dy === 0) {
      return;
    }
    postScroll(event.x, event.y, dx, dy);
  }

  @Builder
  StatusPanel() {
    Column({ space: 8 }) {
      Row({ space: 8 }) {
        Text('HOpenRA · RA · 鸿蒙 P1 · NativeAOT')
          .fontSize(14)
          .fontColor('#E6FFFFFF')
          .fontWeight(FontWeight.Medium)
        Blank()
        Button('复制日志')
          .fontSize(11)
          .height(26)
          .backgroundColor('#33FFFFFF')
          .fontColor(Color.White)
          .onClick(() => {
            this.copyLog();
          })
        Button('收起')
          .fontSize(11)
          .height(26)
          .backgroundColor('#33FFFFFF')
          .fontColor(Color.White)
          .onClick(() => {
            this.togglePanel();
          })
      }
      .width('100%')

      if (this.phase !== '') {
        Text(this.phase)
          .fontSize(12)
          .fontColor('#FF9BE7FF')
          .width('100%')
      }
      if (this.windowInfo !== '') {
        Text(this.windowInfo)
          .fontSize(11)
          .fontColor('#B3FFFFFF')
          .width('100%')
      }
      if (this.permLine !== '') {
        Text(this.permLine)
          .fontSize(12)
          .fontColor(this.permLine.indexOf('granted') >= 0 ? '#FF9BE7A0' : '#FFFF6B6B')
          .width('100%')
      }
      Text('F10 显示/隐藏本面板；关闭后仅显示游戏光标')
        .fontSize(11)
        .fontColor('#80FFFFFF')
        .width('100%')

      if (this.errorText !== '') {
        Text(this.errorText)
          .fontSize(12)
          .fontColor('#FFFF6B6B')
          .width('100%')
      }
      if (this.engineError !== '') {
        Text(this.engineError)
          .fontSize(12)
          .fontColor('#FFFFB454')
          .width('100%')
      }
      Scroll() {
        Text(this.statusText)
          .fontSize(11)
          .fontColor('#CCFFFFFF')
          .fontFamily('monospace')
          .width('100%')
      }
      .height(120)
      .align(Alignment.TopStart)
      .scrollBar(BarState.Auto)

      if (this.engineLog !== '') {
        Scroll() {
          Text(this.engineLog)
            .fontSize(11)
            .fontColor('#CC9BE7FF')
            .fontFamily('monospace')
            .width('100%')
        }
        .height(200)
        .align(Alignment.TopStart)
        .scrollBar(BarState.Auto)
      }
    }
    .width('62%')
    .padding(12)
    .margin(16)
    .backgroundColor('#B3000000')
    .borderRadius(10)
    .alignItems(HorizontalAlign.Start)
  }

  build() {
    Stack({ alignContent: Alignment.TopStart }) {
      XComponent({ type: XComponentType.SURFACE, controller: this.controller })
        .id(SURFACE_ID)
        .width('100%')
        .height('100%')
        .focusable(true)
        .focusOnTouch(true)
        .defaultFocus(true)
        .onKeyEvent((event: KeyEvent) => {
          this.handleKey(event);
        })
        .onMouse((event: MouseEvent) => {
          this.handleMouse(event);
        })
        .onAxisEvent((event: AxisEvent) => {
          this.handleAxis(event);
        })

      if (this.panelOpen) {
        this.StatusPanel()
      }
    }
    .width('100%')
    .height('100%')
    .backgroundColor(Color.Black)
    .expandSafeArea()
  }
}