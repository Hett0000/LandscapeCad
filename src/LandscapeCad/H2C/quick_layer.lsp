;;; quick_layer.lsp
;;; QLAY: inspect a picked entity's layer, including inside DWG xrefs.

(defun h2c-qlay:xref-name (entity / data name flags separator)
  (setq data (entget entity))
  (if (and (= "INSERT" (cdr (assoc 0 data)))
           (setq name (cdr (assoc 2 data)))
           (setq flags (cdr (assoc 70 (tblsearch "BLOCK" name))))
           (/= 0 (logand 12 flags)))
    (if (setq separator (vl-string-position 124 name nil T))
      (substr name (+ separator 2))
      name))
)

(defun h2c-qlay:layer-result (selection / data owner layer source separator references entity name path parents)
  (setq data (entget (car selection)))
  ;; A legacy polyline can be picked as a VERTEX; report its parent layer.
  (if (and (= "VERTEX" (cdr (assoc 0 data)))
           (setq owner (cdr (assoc 330 data)))
           (= "POLYLINE" (cdr (assoc 0 (entget owner)))))
    (setq data (entget owner)))
  (if (setq layer (cdr (assoc 8 data)))
    (progn
      ;; Match QQ when the managed command is unavailable.
      (setq parents (cadddr selection))
      (if (and (= "ATTRIB" (cdr (assoc 0 data)))
               (setq owner (cdr (assoc 330 data)))
               (not (equal owner (car parents))))
        (setq parents (cons owner parents)))
      ;; nentselp gives containers from the innermost to the outermost.
      ;; The layer table name alone can omit outer DWG references.
      (foreach entity parents
        (if (and (wcmatch layer "0,*|0")
                 (setq data (entget entity))
                 (= "INSERT" (cdr (assoc 0 data))))
          (setq layer (cdr (assoc 8 data))))
        (if (setq name (h2c-qlay:xref-name entity))
          (setq references (cons name references))))
      (setq separator (vl-string-position 124 layer nil T)
            source (if separator (substr layer (+ separator 2)) layer)
            path (car references))
      (foreach name (cdr references)
        (setq path (strcat path " → " name)))
      (list source
            (strcat "对象图层：" source
                    (cond
                      (separator
                       (strcat "\n外部参照：" (if path path (substr layer 1 separator))
                               "\n当前图纸中的图层名：" layer))
                      (path (strcat "\n外部参照：" path))
                      (T ""))))))
)

(defun h2c-qlay:copy-layer-native (layer / document window clipboard status object)
  ;; Use the in-process Windows clipboard interface to avoid launching PowerShell.
  (setq status
    (vl-catch-all-apply
      '(lambda ()
         (setq document (vlax-create-object "htmlfile")
               window (vlax-get-property document 'ParentWindow)
               clipboard (vlax-get-property window 'ClipboardData))
         (vlax-invoke-method clipboard 'SetData "Text" layer))
      nil))
  (foreach object (list clipboard window document)
    (if object (vl-catch-all-apply 'vlax-release-object (list object))))
  (eq status :vlax-true)
)

(defun h2c-qlay:copy-layer-fallback (layer / codes value shell status)
  (setq shell (vl-catch-all-apply 'vlax-create-object '("WScript.Shell")))
  (if (not (vl-catch-all-error-p shell))
    (progn
      ;; Pass only numeric character codes to the hidden clipboard process.
      (setq codes (vl-string-translate " " "," (vl-princ-to-string (vl-string->list layer)))
            value (if (member (getvar "LISPSYS") '(nil 0))
                    (strcat "[Text.Encoding]::Default.GetString([byte[]]" codes ")")
                    (strcat "(-join @(foreach ($code in " codes ") {"
                            "if ($code -le 65535) { [char]$code }"
                            "else { [char]::ConvertFromUtf32($code) }}))"))
            status (vl-catch-all-apply
                     'vlax-invoke-method
                     (list shell 'Run
                           (strcat "\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\""
                                   " -NoProfile -NonInteractive -STA -Command \""
                                   "$ErrorActionPreference='Stop'; Set-Clipboard -Value " value "\"")
                           0 :vlax-true)))
      (vl-catch-all-apply 'vlax-release-object (list shell))
      (equal status 0)))
)

(defun h2c-qlay:copy-layer (layer)
  (vl-load-com)
  (or (h2c-qlay:copy-layer-native layer)
      (h2c-qlay:copy-layer-fallback layer))
)

(defun h2c-qlay:query (/ selection result retry)
  (setq retry T)
  (while retry
    (setvar "ERRNO" 0)
    (setq selection (nentselp "\n点选要查询图层的对象，可直接点选参照内的图形 <回车退出>：")
          retry (and (null selection) (= 7 (getvar "ERRNO"))))
    (if retry
      (princ "\n未点中对象，请重试。")))
  (if selection
    (if (setq result (h2c-qlay:layer-result selection))
      (progn
        (princ (strcat "\n" (cadr result)))
        (if (not (h2c-qlay:copy-layer (car result)))
          (princ "\n未能写入剪贴板。")))
      (princ "\n无法读取所选对象的图层。")))
  (princ)
)

(defun h2c-qlay:run ()
  (if (h2c:known-command-p "LANDCAD_LAYERCONTROL")
    (vl-cmdf "_LANDCAD_LAYERCONTROL")
    (h2c-qlay:query))
  (princ))

(if
  (h2c:register-module
    '(("id" . "quick-layer")
      ("name" . "图层控制")
      ("version" . "1.1.0")
      ("namespace" . "h2c-qlay")
      ("entry" . h2c-qlay:run)
      ("commands" . ("QLAY" "QQ"))
      ("default-alias" . "")
      ("min-acad" . 2020)
      ("max-acad" . 2027)))
  (if (not (h2c:known-command-p "QLAY"))
    (defun c:QLAY () (h2c-qlay:run)))
)
(princ)
