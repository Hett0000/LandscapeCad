;;; quick_block.lsp
;;; Native block creation for Windows AutoCAD; ActiveX is only used for extents.
;;; H2C platform module; command: BB (upstream native v3).

(vl-load-com)

(defun cqb:locked-layer-p (layer)
  (/= 0 (logand 4 (cdr (assoc 70 (tblsearch "LAYER" layer)))))
)

(defun cqb:partition-entities (ss / index unlocked locked-count
                                    entity data layer entry layers manual)
  ;; ssname requires a real-valued index above 32767.
  (setq index 0.0 locked-count 0)
  (repeat (sslength ss)
    (setq entity (ssname ss index)
          data (entget entity)
          layer (cdr (assoc 8 data))
          entry (assoc layer layers)
          index (1+ index))
    (if (not entry)
      (setq entry (cons layer (cqb:locked-layer-p layer))
            layers (cons entry layers)))
    (if (cdr entry)
      (setq locked-count (1+ locked-count))
      (progn
        (setq unlocked (cons entity unlocked))
        (if (member (cdr (assoc 0 data)) '("ACAD_PROXY_ENTITY" "XLINE" "RAY"))
          (setq manual T)))))
  (list (reverse unlocked) locked-count manual)
)

(defun cqb:entities-selection (entities / selection entity)
  (setq selection (ssadd))
  (foreach entity entities
    (ssadd entity selection)
  )
  selection
)

(defun cqb:merge-bounds (bounds next)
  (if bounds
    (list (mapcar 'min (car bounds) (car next))
          (mapcar 'max (cadr bounds) (cadr next)))
    next)
)

;; Use DXF geometry for common entities. Destination 1 is UCS, 0 is local WCS.
(defun cqb:simple-extents (data destination / kind thickness extrusion
                                  start end center normal radius span point bounds item elevation)
  (setq kind (cdr (assoc 0 data))
        thickness (cdr (assoc 39 data))
        ;; Use the DXF normal directly for entities inside block definitions.
        extrusion (cond ((cdr (assoc 210 data))) (T '(0.0 0.0 1.0))))
  (if (or (null thickness) (= thickness 0.0))
    (cond
      ((= kind "LINE")
       (setq start (trans (cdr (assoc 10 data)) 0 destination)
             end (trans (cdr (assoc 11 data)) 0 destination))
       (list (mapcar 'min start end) (mapcar 'max start end)))
      ((= kind "POINT")
       (setq center (trans (cdr (assoc 10 data)) 0 destination))
       (list center center))
      ((= kind "CIRCLE")
       (setq center (trans (cdr (assoc 10 data)) extrusion destination)
             normal (trans '(0.0 0.0 1.0) extrusion destination T)
             radius (cdr (assoc 40 data))
             span (mapcar '(lambda (n) (* radius (sqrt (max 0.0 (- 1.0 (* n n))))))
                          normal))
       (list (mapcar '- center span) (mapcar '+ center span)))
      ((and (= kind "LWPOLYLINE")
            (not (vl-some '(lambda (item)
                           (and (member (car item) '(40 41 42 43))
                                (/= 0.0 (cdr item)))) data)))
       (setq elevation (cdr (assoc 38 data)))
       (foreach item data
         (if (= 10 (car item))
           (progn
             (setq point (trans (list (cadr item) (caddr item) (if elevation elevation 0.0))
                                extrusion destination))
             (setq bounds (cqb:merge-bounds bounds (list point point))))))
       bounds)))
)

(defun cqb:com-extents (entity / object low high)
  (setq object (vlax-ename->vla-object entity))
  (vla-GetBoundingBox object 'low 'high)
  (list (vlax-safearray->list low) (vlax-safearray->list high))
)

(defun cqb:selection-center (entities / axes-aligned bounds next entity)
  (setq axes-aligned (and (equal (getvar "UCSXDIR") '(1.0 0.0 0.0) 1e-12)
                          (equal (getvar "UCSYDIR") '(0.0 1.0 0.0) 1e-12)))
  (while (and entities (not (eq bounds 'measure-block)) (not (eq bounds 'pick)))
    (setq entity (car entities)
          entities (cdr entities)
          next (cqb:simple-extents (entget entity) 1))
    (cond
      (next (setq bounds (cqb:merge-bounds bounds next)))
      (axes-aligned
       (setq next (vl-catch-all-apply 'cqb:com-extents (list entity))
             bounds (if (vl-catch-all-error-p next)
                      'pick
                      (cqb:merge-bounds bounds
                        (mapcar '(lambda (p) (trans p 0 1)) next)))))
      (T (setq bounds 'measure-block))))
  (if (listp bounds) (cqb:center bounds) bounds)
)

;; Native -BLOCK has already expressed these entities in the captured UCS.
(defun cqb:block-extents (name / entity data bounds kind next)
  (setq entity (cdr (assoc -2 (tblsearch "BLOCK" name))))
  (while (and entity
              (setq data (entget entity))
              (/= "ENDBLK" (setq kind (cdr (assoc 0 data)))))
    (if (not (member kind '("VERTEX" "SEQEND" "ATTRIB")))
      (progn
        (setq next (cqb:simple-extents data 0))
        (if (not next) (setq next (cqb:com-extents entity)))
        (setq bounds (cqb:merge-bounds bounds next))))
    (setq entity (entnext entity)))
  bounds
)

(defun cqb:require (condition message)
  (if (not condition)
    (progn (setq cqb-failure message) (quit)))
)

(defun cqb:verify-sources (entities present / entity)
  (foreach entity entities
    (cqb:require (eq present (if (entget entity) T nil))
      (if present "无法恢复用于调整基点的原始对象。"
                  "部分对象无法转换为图块。")))
)

(defun cqb:create-definition (name base selection redefine)
  (cond
    (redefine
     (command-s "_.-BLOCK" name "_Yes" "_Mode" "_Delete" "_non" base selection ""))
    (T
     (command-s "_.-BLOCK" name "_Mode" "_Delete" "_non" base selection "")))
  (cqb:require (tblsearch "BLOCK" name) "原生建块失败。")
)

(defun cqb:restore-vars (settings / pair)
  (foreach pair settings
    (vl-catch-all-apply 'setvar (list (car pair) (cdr pair))))
)

(defun cqb:center (extents)
  (mapcar '(lambda (low high) (* 0.5 (+ low high)))
          (car extents)
          (cadr extents))
)

(defun cqb:date-prefix (/ stamp)
  (setq stamp (rtos (getvar "CDATE") 2 6))
  (strcat "H_" (substr stamp 5 4))
)

(defun cqb:char-sum (text / total index)
  (setq total 0
        index 1)
  (while (<= index (strlen text))
    (setq total (+ total (ascii (substr text index 1)))
          index (1+ index))
  )
  total
)

(defun cqb:base36-char (value)
  (substr "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ" (1+ value) 1)
)

(defun cqb:base36-4 (value / text remainder)
  (setq text "")
  (repeat 4
    (setq remainder (rem value 36)
          text      (strcat (cqb:base36-char remainder) text)
          value     (fix (/ value 36)))
  )
  text
)

(defun cqb:random-code (/ seed)
  (setq seed
         (+
           (fix (* 1000000.0 (rem (getvar "CDATE") 1.0)))
           (getvar "MILLISECS")
           (cqb:char-sum (strcat (getvar "LOGINNAME") "|" (getvar "DWGNAME")))))
  (cqb:base36-4 (rem (abs seed) 1679616))
)

(defun cqb:sequence-text (index / text)
  (setq text (itoa index))
  (while (< (strlen text) 3)
    (setq text (strcat "0" text))
  )
  text
)

(defun cqb:next-block-name (/ prefix index name)
  (setq prefix (strcat (cqb:date-prefix) (cqb:random-code))
        index 1)
  (while
    (progn
      (setq name (strcat prefix (cqb:sequence-text index)))
      (if (tblsearch "BLOCK" name)
        (setq index (1+ index))
        nil)
    )
  )
  name
)

(defun cqb:native
       (/ *error* selection partition locked-count source-entities
          source-selection block-name extents center block-ref redefine
          undo-open settings pair entity cqb-failure result rollback-ok ref-data)

  (defun *error* (message)
    (if undo-open
      (progn
        (setq rollback-ok T block-ref (entlast)
              ref-data (if block-ref (entget block-ref)))
        (if (and (= "INSERT" (cdr (assoc 0 ref-data)))
                 (= block-name (cdr (assoc 2 ref-data))))
          (progn
            (vl-catch-all-apply 'entdel (list block-ref))
            (if (entget block-ref) (setq rollback-ok nil))))
        (foreach entity source-entities
          (if (not (entget entity))
            (vl-catch-all-apply 'entdel (list entity)))
          (if (not (entget entity)) (setq rollback-ok nil)))
        (if (and block-name (tblsearch "BLOCK" block-name))
          (vl-catch-all-apply 'command-s
            (list "_.-PURGE" "_Blocks" block-name "_No")))
        (if (and block-name (tblsearch "BLOCK" block-name))
          (setq rollback-ok nil))
        (cqb:restore-vars settings)
        (setq settings nil)
        (vl-catch-all-apply 'command-s '("_.UNDO" "_End"))
        (if (not rollback-ok)
          (princ "\n清理未完成，请使用 UNDO 恢复本次操作。"))
        (setq undo-open nil)))
    (cqb:restore-vars settings)
    (if cqb-failure (setq message cqb-failure))
    (if (and message
             (/= message "Function cancelled")
             (/= message "quit / exit abort"))
      (princ (strcat "\n快速建块失败: " message))
    )
    (princ)
  )

  (setq selection (ssget "_I"))
  (if (not selection)
    (progn
      (prompt "\n请选择需要创建图块的对象: ")
      (setq selection (ssget)))
  )

  (if (not selection)
    (princ "\n未选择对象。")
    (progn
      (setq partition       (cqb:partition-entities selection)
            source-entities (car partition)
            locked-count    (cadr partition))

      (if (not source-entities)
        (progn
          (sssetfirst nil nil)
          (princ "\n所选对象均在锁定图层上，未创建图块。"))
        (progn
          (cqb:require (= 1 (logand 3 (getvar "UNDOCTL")))
            "运行 BB 前请启用完整撤销功能（UNDO 的控制选项设为全部）。")
          (setq center (if (caddr partition) 'pick
                         (cqb:selection-center source-entities)))
          (if (eq center 'pick)
            (progn
              (setq center (getpoint "\n无法自动计算范围，请指定图块基点: "))
              (cqb:require center "未指定基点，未修改图纸。")))
          (setq source-selection (cqb:entities-selection source-entities)
                block-name (cqb:next-block-name))
          (foreach pair '("CMDECHO" "OSMODE" "ATTREQ" "ATTDIA"
                          "ANGBASE" "ANGDIR" "INSUNITS" "INSUNITSDEFSOURCE"
                          "INSUNITSDEFTARGET" "CLAYER")
            (setq settings (cons (cons pair (getvar pair)) settings)))
          (setq result (vl-catch-all-apply 'getvar '("BLOCKCREATEMODE")))
          (if (and (not (vl-catch-all-error-p result)) result)
            (setq settings (cons (cons "BLOCKCREATEMODE" result) settings)))
          (command "_.UNDO" "_Begin")
          (setq undo-open T)
          (foreach pair '("CMDECHO" "OSMODE" "ATTREQ" "ATTDIA" "ANGBASE"
                          "ANGDIR" "INSUNITS" "INSUNITSDEFSOURCE" "INSUNITSDEFTARGET")
            (setvar pair 0))
          (if (cqb:locked-layer-p (getvar "CLAYER"))
            (setvar "CLAYER" (cdr (assoc 8 (entget (car source-entities))))))
          (sssetfirst nil nil)
          (if (eq center 'measure-block)
            (progn
              (cqb:create-definition block-name '(0.0 0.0 0.0) source-selection nil)
              (cqb:verify-sources source-entities nil)
              (command-s "_.OOPS")
              (cqb:verify-sources source-entities T)
              (setq extents (cqb:block-extents block-name))
              (cqb:require extents "无法计算图块范围。")
              (setq center (cqb:center extents))
              (setq redefine T
                    source-selection (cqb:entities-selection source-entities))))
          (cqb:create-definition block-name center source-selection redefine)
          (cqb:verify-sources source-entities nil)
          (command-s "_.-INSERT" block-name "_non" center 1.0 1.0 0.0)
          (setq block-ref (entlast) ref-data (if block-ref (entget block-ref)))
          (cqb:require
            (and (= "INSERT" (cdr (assoc 0 ref-data)))
                 (= block-name (cdr (assoc 2 ref-data))))
            "原生图块插入失败。")
          (cqb:restore-vars settings)
          (command "_.UNDO" "_End")
          (setq undo-open nil settings nil)
          (sssetfirst nil nil)
          (princ (strcat "\n已创建图块: " block-name))
          (if (> locked-count 0)
            (princ (strcat "（已跳过锁定图层对象: " (itoa locked-count) " 个）")))
        )
      )
    )
  )
  (princ)
)

(defun cqb:run ()
  (if (getcname "LANDCAD_QUICKBLOCK")
    (vl-cmdf "_LANDCAD_QUICKBLOCK")
    (cqb:native))
  (princ))

(if
  (h2c:register-module
    '(
      ("id" . "quick-block")
      ("name" . "快速建块")
      ("version" . "1.5.0")
      ("namespace" . "cqb")
      ("entry" . cqb:run)
      ("commands" . ("BB"))
      ("default-alias" . "")
      ("min-acad" . 2021)
      ("max-acad" . 2026)
    )
  )
  (if (and (not (getcname "BB")) (not (member "C:BB" (atoms-family 1))))
    (defun c:BB () (cqb:run) (princ)))
)
(princ)
