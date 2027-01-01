;;; make_block_unique.lsp
;;; H2C make-block-unique module.

(vl-load-com)

(defun mbu:acad ()
  (vlax-get-acad-object)
)

(defun mbu:doc ()
  (vla-get-ActiveDocument (mbu:acad))
)

(defun mbu:true-p (value)
  (or (= value T) (= value :vlax-true) (= value -1))
)

(defun mbu:catch (function arguments / result)
  (setq result (vl-catch-all-apply function arguments))
  (if (vl-catch-all-error-p result) nil result)
)

(defun mbu:get-property (object property / result)
  (if (and object (vlax-property-available-p object property))
    (progn
      (setq result
        (vl-catch-all-apply 'vlax-get-property (list object property))
      )
      (if (vl-catch-all-error-p result) nil result)
    )
    nil
  )
)

(defun mbu:put-property (object property value / result)
  (if (and object (vlax-property-available-p object property T))
    (progn
      (setq result
        (vl-catch-all-apply
          'vlax-put-property
          (list object property value)
        )
      )
      (not (vl-catch-all-error-p result))
    )
    nil
  )
)

(defun mbu:variant->list (value)
  (cond
    ((null value) nil)
    ((= (type value) 'VARIANT)
      (mbu:variant->list (vlax-variant-value value))
    )
    ((= (type value) 'SAFEARRAY)
      (vlax-safearray->list value)
    )
    ((listp value) value)
    (T nil)
  )
)

(defun mbu:point3 (value / point)
  (setq point (mbu:variant->list value))
  (if (and (= (type point) 'LIST) (= (length point) 3))
    (vlax-3d-point point)
    (vlax-3d-point '(0.0 0.0 0.0))
  )
)

(defun mbu:objects->variant (objects / array index)
  (if objects
    (progn
      (setq array
        (vlax-make-safearray
          vlax-vbObject
          (cons 0 (1- (length objects)))
        )
        index 0)
      (foreach object objects
        (vlax-safearray-put-element array index object)
        (setq index (1+ index))
      )
      (vlax-make-variant array)
    )
    nil
  )
)

(defun mbu:object-list (value)
  (cond
    ((vl-catch-all-error-p value) nil)
    ((null value) nil)
    ((listp value) value)
    (T (mbu:variant->list value))
  )
)

(defun mbu:block-by-name (name / blocks result)
  (setq blocks (vla-get-Blocks (mbu:doc))
        result (vl-catch-all-apply 'vla-Item (list blocks name)))
  (if (vl-catch-all-error-p result) nil result)
)

(defun mbu:get-effective-name (reference / effective name)
  (setq effective (mbu:get-property reference 'EffectiveName)
        name (mbu:get-property reference 'Name))
  (if (and effective (/= effective "")) effective name)
)

(defun mbu:add-unique-name (name names / key found existing)
  (setq key (strcase name)
        found nil)
  (foreach existing names
    (if (= key (strcase existing))
      (setq found T)
    )
  )
  (if found names (append names (list name)))
)

(defun mbu:unique-source-names (references / names name reference)
  (setq names nil)
  (foreach reference references
    (setq name (mbu:get-effective-name reference))
    (if name
      (setq names (mbu:add-unique-name name names))
    )
  )
  names
)

(defun mbu:ssget-blocks (/ selection index entity object references)
  (setq selection (ssget "_I" '((0 . "INSERT"))))
  (if (not selection)
    (progn
      (prompt "\n请选择需要唯一化的块引用: ")
      (setq selection (ssget '((0 . "INSERT"))))
    )
  )
  (if selection
    (progn
      (setq index 0
            references nil)
      (while (< index (sslength selection))
        (setq entity (ssname selection index)
              object (vlax-ename->vla-object entity))
        (if object
          (setq references (cons object references))
        )
        (setq index (1+ index))
      )
      (reverse references)
    )
    nil
  )
)

(defun mbu:block-editable-p (block-name / block)
  (setq block (mbu:block-by-name block-name))
  (and
    block
    (not (mbu:true-p (mbu:get-property block 'IsXRef)))
    (not (mbu:true-p (mbu:get-property block 'IsLayout)))
    (not (wcmatch block-name "`**"))
  )
)

(defun mbu:dynamic-reference-p (reference)
  (mbu:true-p (mbu:get-property reference 'IsDynamicBlock))
)

(defun mbu:any-dynamic-reference-p (references / found reference)
  (setq found nil)
  (foreach reference references
    (if (mbu:dynamic-reference-p reference)
      (setq found T)
    )
  )
  found
)

(defun mbu:pad3 (number)
  (cond
    ((< number 10) (strcat "00" (itoa number)))
    ((< number 100) (strcat "0" (itoa number)))
    (T (itoa number))
  )
)

(defun mbu:digit-string-p (text / index length ok char)
  (setq index 1
        length (strlen text)
        ok (> length 0))
  (while (and ok (<= index length))
    (setq char (substr text index 1))
    (if (not (wcmatch char "#"))
      (setq ok nil)
    )
    (setq index (1+ index))
  )
  ok
)

(defun mbu:last-unique-suffix-pos (name / index length found suffix)
  (setq index 1
        length (strlen name)
        found nil)
  (while (<= index (- length 2))
    (if (= (strcase (substr name index 2)) "_U")
      (progn
        (setq suffix (substr name (+ index 2)))
        (if (mbu:digit-string-p suffix)
          (setq found index)
        )
      )
    )
    (setq index (1+ index))
  )
  found
)

(defun mbu:unique-name-base-and-index (source-name / position suffix)
  (setq position (mbu:last-unique-suffix-pos source-name))
  (if position
    (progn
      (setq suffix (substr source-name (+ position 2)))
      (list (substr source-name 1 (1- position)) (atoi suffix))
    )
    (list source-name 0)
  )
)

(defun mbu:next-unique-name (source-name / parsed base index candidate)
  (setq parsed (mbu:unique-name-base-and-index source-name)
        base (car parsed)
        index (1+ (cadr parsed))
        candidate (strcat base "_U" (mbu:pad3 index)))
  (while (tblsearch "BLOCK" candidate)
    (setq index (1+ index)
          candidate (strcat base "_U" (mbu:pad3 index)))
  )
  candidate
)

(defun mbu:copy-block-definition-by-activex
  (source-name new-name / doc blocks source destination objects result object)
  (setq doc (mbu:doc)
        blocks (vla-get-Blocks doc)
        source (mbu:block-by-name source-name))
  (if (or (null source) (tblsearch "BLOCK" new-name))
    nil
    (progn
      (setq destination
        (mbu:catch
          'vla-Add
          (list blocks (vlax-3d-point '(0.0 0.0 0.0)) new-name)
        )
      )
      (if destination
        (progn
          (setq objects nil)
          (vlax-for object source
            (setq objects (cons object objects))
          )
          (if objects
            (setq result
              (vl-catch-all-apply
                'vla-CopyObjects
                (list doc (mbu:objects->variant (reverse objects)) destination)
              )
            )
            (setq result T)
          )
          (if (or (vl-catch-all-error-p result) (not (tblsearch "BLOCK" new-name)))
            (progn
              (mbu:catch 'vla-Delete (list destination))
              nil
            )
            T
          )
        )
        nil
      )
    )
  )
)

(defun mbu:restore-editor-vars (cmdecho filedia cmddia)
  (if cmddia (setvar "CMDDIA" cmddia))
  (if filedia (setvar "FILEDIA" filedia))
  (if cmdecho (setvar "CMDECHO" cmdecho))
)

(defun mbu:copy-block-definition-by-block-editor
  (source-name new-name / old-cmdecho old-filedia old-cmddia result ok block)
  (setq old-cmdecho (getvar "CMDECHO")
        old-filedia (getvar "FILEDIA")
        old-cmddia (getvar "CMDDIA"))
  (setvar "CMDECHO" 0)
  (setvar "FILEDIA" 0)
  (setvar "CMDDIA" 0)
  (setq result
    (vl-catch-all-apply
      '(lambda ()
        (command "_.BEDIT" source-name)
        (command "_.BSAVEAS" new-name)
        (command "_.BCLOSE" "_Save")
      )
      nil
    )
  )
  (setq ok
    (and
      (not (vl-catch-all-error-p result))
      (tblsearch "BLOCK" new-name)
    )
  )
  (if (not ok)
    (progn
      (vl-catch-all-apply
        '(lambda () (command "_.BCLOSE" "_Discard"))
        nil
      )
      (setq block (mbu:block-by-name new-name))
      (if block
        (mbu:catch 'vla-Delete (list block))
      )
    )
  )
  (mbu:restore-editor-vars old-cmdecho old-filedia old-cmddia)
  ok
)

(defun mbu:copy-block-definition (source-name new-name dynamic-p)
  (if dynamic-p
    (mbu:copy-block-definition-by-block-editor source-name new-name)
    (or
      (mbu:copy-block-definition-by-activex source-name new-name)
      (mbu:copy-block-definition-by-block-editor source-name new-name)
    )
  )
)

(defun mbu:get-owner-space (reference / doc owner-id owner)
  (setq doc (mbu:doc)
        owner-id (mbu:get-property reference 'OwnerID)
        owner
        (if owner-id
          (mbu:catch 'vla-ObjectIdToObject (list doc owner-id))
          nil
        ))
  (if owner
    owner
    (if (= (getvar "CVPORT") 1)
      (vla-get-PaperSpace doc)
      (vla-get-ModelSpace doc)
    )
  )
)

(defun mbu:copy-common-properties (from to / properties value property)
  (setq properties
    '(
      Layer Color TrueColor Linetype LinetypeScale Lineweight
      PlotStyleName Transparency Visible Material Normal
    )
  )
  (foreach property properties
    (setq value (mbu:get-property from property))
    (if value
      (mbu:put-property to property value)
    )
  )
)

(defun mbu:get-attributes (reference / result)
  (setq result
    (vl-catch-all-apply 'vlax-invoke (list reference 'GetAttributes))
  )
  (mbu:object-list result)
)

(defun mbu:attribute-snapshot (attribute / properties value data property)
  (setq properties
    '(
      TextString InsertionPoint AlignmentPoint Height Rotation Layer
      Color TrueColor Linetype LinetypeScale Lineweight Invisible
    )
    data nil)
  (foreach property properties
    (setq value (mbu:get-property attribute property))
    (if value
      (setq data (cons (cons property value) data))
    )
  )
  (reverse data)
)

(defun mbu:attribute-map (reference / items attribute tag map)
  (setq map nil
        items (mbu:get-attributes reference))
  (foreach attribute items
    (setq tag (mbu:get-property attribute 'TagString))
    (if tag
      (setq map
        (cons
          (cons (strcase tag) (mbu:attribute-snapshot attribute))
          map
        )
      )
    )
  )
  map
)

(defun mbu:apply-attribute-map (reference map / items attribute tag data pair)
  (setq items (mbu:get-attributes reference))
  (foreach attribute items
    (setq tag (mbu:get-property attribute 'TagString))
    (if tag
      (progn
        (setq data (cdr (assoc (strcase tag) map)))
        (foreach pair data
          (mbu:put-property attribute (car pair) (cdr pair))
        )
        (mbu:catch 'vla-Update (list attribute))
      )
    )
  )
)

(defun mbu:get-dynamic-properties (reference / result)
  (setq result
    (vl-catch-all-apply
      'vlax-invoke
      (list reference 'GetDynamicBlockProperties)
    )
  )
  (mbu:object-list result)
)

(defun mbu:dynamic-property-map (reference / items property name value map)
  (setq map nil
        items (mbu:get-dynamic-properties reference))
  (foreach property items
    (setq name (mbu:get-property property 'PropertyName)
          value (mbu:get-property property 'Value))
    (if name
      (setq map (cons (cons (strcase name) value) map))
    )
  )
  map
)

(defun mbu:apply-dynamic-property-map
  (reference map / items property name value readonly)
  (setq items (mbu:get-dynamic-properties reference))
  (foreach property items
    (setq name (mbu:get-property property 'PropertyName)
          readonly (mbu:get-property property 'ReadOnly))
    (if (and name (not (mbu:true-p readonly)))
      (progn
        (setq value (cdr (assoc (strcase name) map)))
        (if value
          (mbu:put-property property 'Value value)
        )
      )
    )
  )
)

(defun mbu:replace-reference
  (old-reference new-name / owner insertion sx sy sz rotation new-reference
                            attribute-map dynamic-map result)
  (setq owner (mbu:get-owner-space old-reference)
        insertion (mbu:point3 (mbu:get-property old-reference 'InsertionPoint))
        sx (mbu:get-property old-reference 'XScaleFactor)
        sy (mbu:get-property old-reference 'YScaleFactor)
        sz (mbu:get-property old-reference 'ZScaleFactor)
        rotation (mbu:get-property old-reference 'Rotation)
        attribute-map (mbu:attribute-map old-reference)
        dynamic-map (mbu:dynamic-property-map old-reference))
  (if (null sx) (setq sx 1.0))
  (if (null sy) (setq sy 1.0))
  (if (null sz) (setq sz 1.0))
  (if (null rotation) (setq rotation 0.0))
  (setq result
    (vl-catch-all-apply
      '(lambda ()
        (setq new-reference
          (vla-InsertBlock owner insertion new-name sx sy sz rotation)
        )
        (mbu:copy-common-properties old-reference new-reference)
        (mbu:apply-dynamic-property-map new-reference dynamic-map)
        (mbu:apply-attribute-map new-reference attribute-map)
        (mbu:catch 'vla-Update (list new-reference))
        (vla-Delete old-reference)
        T
      )
      nil
    )
  )
  (if (vl-catch-all-error-p result)
    (progn
      (if new-reference
        (mbu:catch 'vla-Delete (list new-reference))
      )
      nil
    )
    T
  )
)

(defun mbu:replace-references (references new-name / ok fail reference)
  (setq ok 0
        fail 0)
  (foreach reference references
    (if (mbu:replace-reference reference new-name)
      (setq ok (1+ ok))
      (setq fail (1+ fail))
    )
  )
  (list ok fail)
)

(defun mbu:names->text (names / text name)
  (setq text "")
  (foreach name names
    (setq text (if (= text "") name (strcat text ", " name)))
  )
  text
)

(defun mbu:run
  (/ *error* old-error doc references names source-name new-name dynamic-p
     counts undo-open)
  (setq doc (mbu:doc)
        old-error *error*)
  (defun *error* (message)
    (if undo-open
      (progn
        (mbu:catch 'vla-EndUndoMark (list doc))
        (setq undo-open nil)
      )
    )
    (setq *error* old-error)
    (if (and
          message
          (/= message "Function cancelled")
          (/= message "quit / exit abort"))
      (prompt (strcat "\n图块唯一化失败: " message))
    )
    (princ)
  )

  (setq references (mbu:ssget-blocks))
  (cond
    ((null references)
      (prompt "\n未选择可处理的块引用。")
    )
    ((/= (length (setq names (mbu:unique-source-names references))) 1)
      (prompt (strcat "\n检测到多个原始块名: " (mbu:names->text names)))
      (prompt "\n已取消。请选择同一种原始块后重试。")
    )
    (T
      (setq source-name (car names))
      (if (not (mbu:block-editable-p source-name))
        (prompt (strcat "\n原始块不可处理: " source-name))
        (progn
          (setq new-name (mbu:next-unique-name source-name)
                dynamic-p (mbu:any-dynamic-reference-p references))
          (vla-StartUndoMark doc)
          (setq undo-open T)
          (prompt (strcat "\n原始块名: " source-name))
          (prompt (strcat "\n新块名: " new-name))
          (prompt "\n正在复制块定义...")
          (if (not (mbu:copy-block-definition source-name new-name dynamic-p))
            (prompt "\n复制块定义失败，未替换任何块引用。")
            (progn
              (prompt "\n正在替换选中的块引用...")
              (setq counts (mbu:replace-references references new-name))
              (prompt (strcat "\n已生成唯一块: " new-name))
              (prompt
                (strcat "\n已替换块引用: " (itoa (car counts)) " 个")
              )
              (prompt
                (strcat "\n未处理对象: " (itoa (cadr counts)) " 个")
              )
            )
          )
          (vla-EndUndoMark doc)
          (setq undo-open nil)
        )
      )
    )
  )
  (setq *error* old-error)
  (princ)
)

(if
  (h2c:register-module
    '(
      ("id" . "make-block-unique")
      ("name" . "块唯一化")
      ("version" . "1.0.0")
      ("namespace" . "mbu")
      ("entry" . mbu:run)
      ("commands" . ("MBU" "MAKEBLOCKUNIQUE"))
      ("default-alias" . "")
      ("min-acad" . 2021)
      ("max-acad" . 2026)
    )
  )
  (progn
    (if (not (member "C:MBU" (atoms-family 1)))
      (defun c:MBU () (mbu:run) (princ)))
    (if (not (member "C:MAKEBLOCKUNIQUE" (atoms-family 1)))
      (defun c:MAKEBLOCKUNIQUE () (mbu:run) (princ)))
  )
)

(princ)
