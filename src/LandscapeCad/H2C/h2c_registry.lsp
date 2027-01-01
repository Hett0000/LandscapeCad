;;; h2c_registry.lsp
;;; Module metadata validation and registry.

(defun h2c:registry-reset ()
  (setq h2c:*modules* nil
        h2c:*fixed-commands* '("H2CKEY" "H2CM"))
)

(defun h2c:field (key data)
  (cdr (assoc key data))
)

(defun h2c:string-list-p (items / ok item)
  (setq ok (and (listp items) items))
  (foreach item items
    (if (/= (type item) 'STR)
      (setq ok nil)
    )
  )
  ok
)

(defun h2c:digits-p (text / index length ok char)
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

(defun h2c:split-version (text / first second)
  (setq first (vl-string-search "." text))
  (if first
    (setq second (vl-string-search "." text (1+ first)))
  )
  (if (and first second)
    (list
      (substr text 1 first)
      (substr text (+ first 2) (- second first 1))
      (substr text (+ second 2))
    )
    nil
  )
)

(defun h2c:version-p (text / parts)
  (and
    (= (type text) 'STR)
    (setq parts (h2c:split-version text))
    (= (length parts) 3)
    (h2c:digits-p (nth 0 parts))
    (h2c:digits-p (nth 1 parts))
    (h2c:digits-p (nth 2 parts))
  )
)

(defun h2c:id-p (text / index length char ok)
  (setq index 1
        length (if (= (type text) 'STR) (strlen text) 0)
        ok (> length 0))
  (while (and ok (<= index length))
    (setq char (substr text index 1))
    (if (not (wcmatch char "[a-z0-9-]"))
      (setq ok nil)
    )
    (setq index (1+ index))
  )
  (and ok
       (not (= (substr text 1 1) "-"))
       (not (= (substr text length 1) "-")))
)

(defun h2c:module-by-id (id / found module)
  (foreach module h2c:*modules*
    (if (= (strcase id) (strcase (h2c:field "id" module)))
      (setq found module)
    )
  )
  found
)

(defun h2c:namespace-used-p (namespace / found module)
  (foreach module h2c:*modules*
    (if (= (strcase namespace) (strcase (h2c:field "namespace" module)))
      (setq found T)
    )
  )
  found
)

(defun h2c:fixed-command-p (name / upper)
  (setq upper (strcase name))
  (if (member upper h2c:*fixed-commands*) T nil)
)

(defun h2c:register-module (data / id name version namespace entry commands
                                 default-alias min-acad max-acad acad-year
                                 valid command)
  (setq id (h2c:field "id" data)
        name (h2c:field "name" data)
        version (h2c:field "version" data)
        namespace (h2c:field "namespace" data)
        entry (h2c:field "entry" data)
        commands (h2c:field "commands" data)
        default-alias (h2c:field "default-alias" data)
        min-acad (h2c:field "min-acad" data)
        max-acad (h2c:field "max-acad" data)
        acad-year (h2c:acad-year)
        valid T)

  (if (not (h2c:id-p id))
    (progn (h2c:record-error "registry" "module-id" "模块 ID 无效") (setq valid nil))
  )
  (if (or (/= (type name) 'STR) (= name ""))
    (progn (h2c:record-error id "module-name" "模块名称无效") (setq valid nil))
  )
  (if (not (h2c:version-p version))
    (progn (h2c:record-error id "version" "模块版本必须为 MAJOR.MINOR.PATCH") (setq valid nil))
  )
  (if (or (/= (type namespace) 'STR) (= namespace "") (vl-string-search ":" namespace))
    (progn (h2c:record-error id "namespace" "模块命名空间无效") (setq valid nil))
  )
  (if (/= (type entry) 'SYM)
    (progn (h2c:record-error id "entry" "模块入口必须是函数符号") (setq valid nil))
  )
  (if (not (h2c:string-list-p commands))
    (progn (h2c:record-error id "commands" "固定命令列表无效") (setq valid nil))
  )
  (if (/= (type default-alias) 'STR)
    (progn (h2c:record-error id "default-alias" "默认缩写必须是字符串") (setq valid nil))
  )
  (if (or (/= (type min-acad) 'INT) (/= (type max-acad) 'INT) (> min-acad max-acad))
    (progn (h2c:record-error id "compatibility" "AutoCAD 版本范围无效") (setq valid nil))
  )
  (if (and valid (h2c:module-by-id id))
    (progn (h2c:record-error id "duplicate" "模块 ID 重复") (setq valid nil))
  )
  (if (and valid (h2c:namespace-used-p namespace))
    (progn (h2c:record-error id "duplicate" "模块命名空间重复") (setq valid nil))
  )
  (if valid
    (foreach command commands
      (if (h2c:fixed-command-p command)
        (progn
          (h2c:record-error id "commands" (strcat "固定命令重复: " command))
          (setq valid nil)
        )
      )
    )
  )

  (cond
    ((not valid) nil)
    ((not acad-year)
      (h2c:record-warning id "compatibility" "无法识别当前 AutoCAD 版本，模块已跳过")
      (setq h2c:*load-skipped* (1+ h2c:*load-skipped*))
      nil
    )
    ((or (< acad-year min-acad) (> acad-year max-acad))
      (h2c:record-warning id "compatibility" "当前 AutoCAD 版本不在模块支持范围内")
      (setq h2c:*load-skipped* (1+ h2c:*load-skipped*))
      nil
    )
    (T
      (setq data
        (append
          data
          (list
            (cons "alias" "")
            (cons "status" "loaded")
          )
        )
      )
      (setq h2c:*modules* (append h2c:*modules* (list data)))
      (foreach command commands
        (setq h2c:*fixed-commands*
          (cons (strcase command) h2c:*fixed-commands*)
        )
      )
      T
    )
  )
)

(defun h2c:update-module-field (id key value / result module)
  (setq result nil)
  (foreach module h2c:*modules*
    (if (= (strcase id) (strcase (h2c:field "id" module)))
      (setq result
        (append
          result
          (list (subst (cons key value) (assoc key module) module))
        )
      )
      (setq result (append result (list module)))
    )
  )
  (setq h2c:*modules* result)
  (h2c:module-by-id id)
)

(princ)
