# ImageViewer（漫遊）
一款基於 WPF 的 Windows 圖片檢視器，支援圖片、壓縮包與 PDF 的瀏覽，面向漫畫/圖集場景最佳化。  
A WPF-based Windows image viewer that supports images, archives, and PDFs, optimized for comics and galleries.

## 主要功能 / Features
- 多格式瀏覽：常見圖片、RAW、PDF、壓縮包（支援密碼）。  
- 多檢視模式：單圖、雙頁、漫畫長條、瀑布流縮圖。  
- 便捷導航：縮放/適應/原始尺寸、拖拽平移、全屏、幻燈片（可隨機）。  
- 收藏與管理：圖片書籤、收藏資料夾、Ctrl+Tab 快速切換。 
- 檔案與批次操作：複製到剪貼簿、資源管理器定位、刪除到回收站、LocalSend 分享、批次旋轉/分享/刪除/重新命名/壓縮/列印/收藏（瀑布流）。  
- 設定豐富：主題與背景、滾輪行為、過濾器、子資料夾掃描、檔案關聯（圖片格式）。  

- Multi-format viewing: common images, RAW, PDF, archives (with password support).
- View modes: single, double-page, long-strip, and waterfall thumbnails.
- Navigation: zoom/fit/actual size, pan, fullscreen, slideshow (random supported).
- Library: bookmarks, favorite folders, quick switch with Ctrl+Tab.
- File & batch actions: copy to clipboard, locate in Explorer, recycle-bin delete, LocalSend share, batch rotate/share/delete/rename/zip/print/bookmark (waterfall view).
- Settings: themes/backgrounds, mouse wheel behavior, filters, subfolder scan, file associations (image formats).

## 支援格式 / Supported formats
- 圖片 / Images: `.jpg` `.jpeg` `.png` `.gif` `.bmp` `.webp` `.tiff` `.tif` `.ico`
- RAW: `.dng` `.cr2` `.cr3` `.nef` `.arw` `.raf` `.rw2` `.orf` `.pef` `.srw`
- 擴充套件 / Extended: `.avif` `.heic` `.heif` `.jxl` `.psd` `.tga` `.exr` `.dds` `.wp2`
- 壓縮包 / Archives: `.zip` `.cbz` `.rar` `.cbr`
- 文件 / Documents: `.pdf`

## 快速上手 / Quick start
1. `Ctrl+O` 開啟圖片/壓縮包/PDF，或 `Ctrl+F` 開啟資料夾。  
2. 支援拖拽檔案/資料夾到視窗內直接載入。  
3. 頂部工具欄可切換單圖/雙頁/漫畫模式與瀑布流檢視。  
4. 在設定中可開啟子資料夾掃描、過濾器與檔案關聯。  

1. Press `Ctrl+O` to open image/archive/PDF, or `Ctrl+F` to open a folder.
2. Drag files/folders into the window to load.
3. Use the top toolbar to switch modes and waterfall view.
4. Enable subfolder scan, filters, and file associations in Settings.

## 快捷鍵（視窗啟用時） / Shortcuts (window active)
說明：快捷鍵僅在本視窗啟用時生效，不註冊系統級全域性熱鍵。  
Note: shortcuts are app-scoped and do not register system-wide global hotkeys.

- 檔案 / Files: `Ctrl+O` 開啟檔案, `Ctrl+F` 開啟資料夾, `Ctrl+Tab` 切換收藏資料夾  
  `Ctrl+O` open file, `Ctrl+F` open folder, `Ctrl+Tab` switch favorite folders
- 導航 / Navigation: `←/→` or `A/D` 上一張/下一張, `Space` 下一張, `PgUp/PgDn` 上一張/下一張, `Home/End` 首張/末張  
  `←/→` or `A/D` prev/next, `Space` next, `PgUp/PgDn` prev/next, `Home/End` first/last
- 檢視 / View: `F11` 全屏, `Esc` 退出全屏/關閉, `+/-` 縮放, `Ctrl+0` 適應/原始尺寸切換  
  `F11` fullscreen, `Esc` exit fullscreen/close, `+/-` zoom, `Ctrl+0` fit/actual size toggle
- 功能 / Actions: `M` 切換瀏覽模式, `S` 幻燈片, `B` 收藏/取消收藏, `Ctrl+C` 複製到剪貼簿, `Delete` 刪除圖片, `Ctrl+Shift+F` 啟用/關閉過濾, `Ctrl+P` 列印  
  `M` mode switch, `S` slideshow, `B` bookmark toggle, `Ctrl+C` copy to clipboard, `Delete` delete image, `Ctrl+Shift+F` toggle filter, `Ctrl+P` print

## 配置與資料位置 / Configuration & data
- 設定檔案 / Settings: `%APPDATA%\ImageViewer\settings.json`
- 檔案關聯 / File associations: 在“設定 → 關聯設定”中為圖片格式寫入使用者級登錄檔（PDF/壓縮包僅支援應用內開啟）。  
  Set image format associations in “Settings → Associations” (PDF/archives only open inside the app).
- LocalSend: 在設定中指定 LocalSend 執行檔路徑後可一鍵分享圖片。  
  Set LocalSend executable path in Settings to enable one-click sharing.
- 過濾器 / Filters: 僅對普通資料夾掃描生效，壓縮包/PDF 不適用。  
  Applies only to folder scans; archives/PDF are excluded.

## PDF 說明 / PDF notes
PDF 渲染依賴 `pdfium.dll`。如果啟動後提示缺失或架構不匹配，請將正確架構的 `pdfium.dll` 放在執行檔同目錄。  
PDF rendering relies on `pdfium.dll`. If missing or architecture mismatched, place the correct `pdfium.dll` next to the executable.


## 多種主題
