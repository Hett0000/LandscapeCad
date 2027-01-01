;;; LandscapeCad / H2C CAD 1.6.3. This loader does not install a second menu.
(vl-load-com)

(defun lsht:load (file / path err)
  (setq path (strcat lsht:dir file)
        err (vl-catch-all-apply 'load (list path)))
  (if (vl-catch-all-error-p err)
    (progn
      (prompt (strcat "\n无法加载 " path "  " (vl-catch-all-error-message err)))
      (if (member "H2C:RECORD-ERROR" (atoms-family 1))
        (h2c:record-error file "LOAD" (vl-catch-all-error-message err)))
      nil)
    T))

(defun lsht:init-core ()
  (if (and (member "H2C:MODULE-BY-ID" (atoms-family 1))
           (member "H2C:KNOWN-COMMAND-P" (atoms-family 1))
           (member "C:H2CKEY" (atoms-family 1)))
    T
    (if (and (lsht:load "h2c_diagnostics.lsp")
             (lsht:load "h2c_registry.lsp")
             (lsht:load "h2c_shortcuts.lsp"))
      (progn
        (defun h2c:acad-year ()
          (cdr (assoc (substr (getvar "ACADVER") 1 4)
                      '(("23.1" . 2020) ("24.0" . 2021) ("24.1" . 2022) ("24.2" . 2023)
                        ("24.3" . 2024) ("25.0" . 2025) ("25.1" . 2026)))))
        (setq h2c:*platform-version* "1.6.3" h2c:*config-version* "1")
        (h2c:diagnostics-reset)
        (h2c:registry-reset)
        T))))

(defun lsht:register (id name version entry commands)
  (if (not (h2c:module-by-id id))
    (h2c:register-module
      (list (cons "id" id) (cons "name" name) (cons "namespace" id)
            (cons "version" version) (cons "entry" entry) (cons "commands" commands)
            '("min-acad" . 2020) '("max-acad" . 2026) '("default-alias" . "")))))

;;; Load managed tools on demand if the bundle has not already registered them.
(defun lsht:net (id file cmd / path result commands)
  (setq commands (h2c:field "commands" (h2c:module-by-id id))
        path (strcat lsht:dir file))
  (cond
    ((or (not commands) (not (member cmd commands)))
      (prompt (strcat "\n当前 H2C 模块不支持 " cmd "，请检查已加载的版本。")))
    ((vl-every 'h2c:known-command-p commands)
      (vl-cmdf (strcat "_" cmd)))
    ((vl-some 'h2c:known-command-p commands)
      (prompt (strcat "\n部分命令已被占用，请检查重复加载的模块 " id)))
    ((not (findfile path))
      (prompt (strcat "\n缺少 H2C 组件 " path)))
    (T
      (setq result (vl-catch-all-apply 'vl-cmdf (list "_.NETLOAD" path)))
      (if (and (not (vl-catch-all-error-p result)) (vl-every 'h2c:known-command-p commands))
        (vl-cmdf (strcat "_" cmd))
        (progn
          (h2c:record-error id "NETLOAD" path)
          (prompt (strcat "\n组件未加载，请检查版本和受信任位置 " path)))))))

(defun lsht:svg ()
  (if (member (h2c:acad-year) '(2020 2021 2022 2023 2024 2025 2026))
    (lsht:net "svg-import" "SvgImport.dll" "SVGIMPORT")
    (prompt "\n当前版本需另配 SVG 导入组件。"))
  (princ))
(defun lsht:slope () (lsht:net "h2-slope" "H2Slope.dll" "H2SLOPE") (princ))
(defun lsht:ime-file ()
  (cond ((= 2020 (h2c:acad-year)) "CAD_AutoIME_2020.dll")
        ((member (h2c:acad-year) '(2025 2026)) "CAD_AutoIME_2025-2026.dll")
        (T "CAD_AutoIME_2021-2024.dll")))
(defun lsht:ime () (lsht:net "auto-ime" (lsht:ime-file) "IMESTATUS") (princ))

(defun lsht:setup (/ row mod alias)
  (foreach row '(("quick-block" "quick_block.lsp")
                 ("make-block-unique" "make_block_unique.lsp")
                 ("quick-layer" "quick_layer.lsp"))
    (if (not (h2c:module-by-id (car row))) (lsht:load (cadr row))))
  (lsht:register "svg-import" "SVG 导入" "1.0.1" 'lsht:svg '("SVGIMPORT" "IMPORTSVG"))
  (lsht:register "h2-slope" "实时坡度" "0.7.9" 'lsht:slope
    '("H2SLOPE" "H2SPEDIT" "H2SPMOVE" "H2SPSET" "H2SPSCALE" "H2SPCHECK" "H2SPDETACH"))
  (lsht:register "auto-ime" "输入法自动切换" "1.3.0" 'lsht:ime
    '("IMESTATUS" "IMEON" "IMEOFF" "IMEDEBUG"))
  ;; LandscapeCad resolves inherited aliases and local overrides together.
  ;; A second vlax-add-cmd registration would keep cleared aliases active.
  (if (not (getcname "LANDCAD_SYSTEM"))
    (foreach mod h2c:*modules*
      (if (and (= "" (h2c:field "alias" mod))
               (setq alias (getenv (h2c:alias-env-key mod))) (/= alias "") (/= (strcase alias) "QQ"))
        (h2c:set-alias mod alias nil))))
  (setq lsht:complete (vl-every 'h2c:module-by-id
          '("quick-block" "make-block-unique" "quick-layer" "svg-import" "h2-slope" "auto-ime"))))

(defun lsht:run (cmd / mod id)
  (if (and lsht:ready (not lsht:complete)) (lsht:setup))
  (cond
    ((not lsht:ready) (prompt "\nH2C 初始化失败，请检查插件目录和受信任位置。"))
    ((= cmd "H2CKEY") (c:H2CKEY))
    (T
      (foreach mod h2c:*modules*
        (if (member cmd (h2c:field "commands" mod)) (setq id (h2c:field "id" mod))))
      (cond
        ((= id "svg-import") (lsht:svg))
        ((= id "h2-slope") (lsht:net id "H2Slope.dll" cmd))
        ((= id "auto-ime") (lsht:net id (lsht:ime-file) cmd))
        (id (apply (h2c:field "entry" (h2c:module-by-id id)) nil))
        (T (prompt (strcat "\n命令未加载，请检查 H2C 文件与受信任位置 " cmd))))))
  (princ))

(setq lsht:ready (lsht:init-core) lsht:complete nil)
(princ)
