;;; h2c_shortcuts.lsp
;;; Persistent user aliases and H2CKEY command.

(vl-load-com)

(setq h2c:*protected-commands* '("H2CKEY" "QQ"))

(defun h2c:replace-char (text old new / index result char)
  (setq index 1
        result "")
  (while (<= index (strlen text))
    (setq char (substr text index 1))
    (setq result (strcat result (if (= char old) new char)))
    (setq index (1+ index))
  )
  result
)

(defun h2c:alias-env-key (module)
  (strcat
    "H2C_CAD_H_ALIAS_"
    (strcase
      (h2c:replace-char (h2c:field "id" module) "-" "_")
    )
  )
)

(defun h2c:alias-valid-format-p (alias / index length char ok)
  (setq alias (strcase alias)
        index 1
        length (strlen alias)
        ok (and (>= length 1) (<= length 32)))
  (if (and ok (not (wcmatch (substr alias 1 1) "[A-Z]")))
    (setq ok nil)
  )
  (while (and ok (<= index length))
    (setq char (substr alias index 1))
    (if (not (wcmatch char "[A-Z0-9_-]"))
      (setq ok nil)
    )
    (setq index (1+ index))
  )
  ok
)

(defun h2c:alias-owner (alias / owner module)
  (foreach module h2c:*modules*
    (if (and
          (/= (h2c:field "alias" module) "")
          (= (strcase alias) (strcase (h2c:field "alias" module))))
      (setq owner module)
    )
  )
  owner
)

(defun h2c:known-command-p (name / result)
  (setq result (vl-catch-all-apply 'getcname (list name)))
  (and
    (not (vl-catch-all-error-p result))
    (= (type result) 'STR)
    (/= result "")
  )
)

(defun h2c:validate-alias (module alias / owner)
  (setq alias (strcase alias))
  (cond
    ((not (h2c:alias-valid-format-p alias))
      "缩写必须以字母开头，仅含字母、数字、下划线或连字符，长度为 1-32。"
    )
    ((h2c:fixed-command-p alias)
      "缩写与 H2C 固定命令冲突。"
    )
    ((member alias h2c:*protected-commands*)
      "缩写与 H2C 平台命令冲突。"
    )
    ((and
       (setq owner (h2c:alias-owner alias))
       (/= (h2c:field "id" owner) (h2c:field "id" module)))
      "缩写已被其他 H2C 模块使用。"
    )
    ((h2c:known-command-p alias)
      "缩写与当前 AutoCAD 命令冲突。"
    )
    (T nil)
  )
)

(defun h2c:remove-alias-command (alias)
  (if (and alias (/= alias ""))
    (vl-catch-all-apply 'vlax-remove-cmd (list alias))
  )
)

(defun h2c:remove-all-aliases (/ pair)
  (foreach pair h2c:*registered-aliases*
    (h2c:remove-alias-command (car pair))
  )
  (setq h2c:*registered-aliases* nil)
  (princ)
)

(defun h2c:add-alias-command (alias entry / result)
  (setq result
    (vl-catch-all-apply 'vlax-add-cmd (list alias entry))
  )
  (if (or (vl-catch-all-error-p result) (null result))
    nil
    T
  )
)

(defun h2c:remember-alias (alias id)
  (setq h2c:*registered-aliases*
    (cons
      (cons alias id)
      h2c:*registered-aliases*
    )
  )
)

(defun h2c:forget-alias (alias / result pair)
  (setq result nil)
  (foreach pair h2c:*registered-aliases*
    (if (/= (strcase alias) (strcase (car pair)))
      (setq result (cons pair result))
    )
  )
  (setq h2c:*registered-aliases* (reverse result))
)

(defun h2c:setenv-safe (key value / result)
  (setq result (vl-catch-all-apply 'setenv (list key value)))
  (not (vl-catch-all-error-p result))
)

(defun h2c:rollback-alias (module old new / id)
  (setq id (h2c:field "id" module))
  (h2c:remove-alias-command new)
  (h2c:forget-alias new)
  (if (/= old "")
    (if (h2c:add-alias-command old (h2c:field "entry" module))
      (h2c:remember-alias old id)
      (h2c:record-error id "alias-rollback" "旧缩写未能重新注册")
    )
  )
  (h2c:update-module-field id "alias" old)
)

(defun h2c:set-alias (module alias persist / old error-text entry key saved)
  (setq alias (strcase alias)
        old (h2c:field "alias" module)
        entry (h2c:field "entry" module)
        key (h2c:alias-env-key module)
        saved T)
  (cond
    ((= alias old) T)
    ((setq error-text (h2c:validate-alias module alias))
      (prompt (strcat "\n无法设置缩写: " error-text))
      nil
    )
    ((not (h2c:add-alias-command alias entry))
      (prompt "\n无法注册新缩写，原配置保持不变。")
      nil
    )
    (T
      (h2c:remember-alias alias (h2c:field "id" module))
      (if (/= old "")
        (progn
          (h2c:remove-alias-command old)
          (h2c:forget-alias old)
        )
      )
      (h2c:update-module-field (h2c:field "id" module) "alias" alias)
      (if persist
        (if (not
              (and
                (h2c:setenv-safe key alias)
                (h2c:setenv-safe
                  "H2C_CAD_H_CONFIG_VERSION"
                  h2c:*config-version*
                )
              )
            )
          (progn
            (h2c:setenv-safe key old)
            (h2c:rollback-alias module old alias)
            (prompt "\n配置保存失败，新缩写已回滚。")
            (setq saved nil)
          )
        )
      )
      saved
    )
  )
)

(defun h2c:clear-alias (module persist / old key previous saved)
  (setq old (h2c:field "alias" module))
  (setq key (h2c:alias-env-key module)
        previous (getenv key)
        saved T)
  (if persist
    (if (not
          (and
            (h2c:setenv-safe key "")
            (h2c:setenv-safe
              "H2C_CAD_H_CONFIG_VERSION"
              h2c:*config-version*
            )
          )
        )
      (progn
        (h2c:setenv-safe key (if previous previous old))
        (prompt "\n配置保存失败，缩写未清除。")
        (setq saved nil)
      )
    )
  )
  (if (and saved (/= old ""))
    (progn
      (h2c:remove-alias-command old)
      (h2c:forget-alias old)
      (h2c:update-module-field (h2c:field "id" module) "alias" "")
    )
  )
  saved
)

(defun h2c:restore-aliases (/ module stored error-text)
  (if (not
        (h2c:setenv-safe
          "H2C_CAD_H_CONFIG_VERSION"
          h2c:*config-version*
        )
      )
    (h2c:record-warning "shortcuts" "config" "配置版本写入失败")
  )
  (foreach module h2c:*modules*
    (setq stored (getenv (h2c:alias-env-key module)))
    (if (null stored)
      (setq stored (h2c:field "default-alias" module))
    )
    (if (and stored (/= stored ""))
      (progn
        (setq stored (strcase stored)
              error-text (h2c:validate-alias module stored))
        (if error-text
          (h2c:record-warning
            (h2c:field "id" module)
            "alias"
            (strcat stored " - " error-text)
          )
          (if (not (h2c:set-alias module stored nil))
            (h2c:record-warning
              (h2c:field "id" module)
              "alias"
              (strcat stored " - 动态注册失败")
            )
          )
        )
      )
    )
  )
  (princ)
)

(defun h2c:commands-text (commands / text command)
  (setq text "")
  (foreach command commands
    (setq text
      (if (= text "")
        command
        (strcat text ", " command)
      )
    )
  )
  text
)

(defun h2c:show-modules (/ index module alias)
  (prompt (strcat "\nH2C CAD 版本: " h2c:*platform-version*))
  (setq index 1)
  (foreach module h2c:*modules*
    (setq alias (h2c:field "alias" module))
    (prompt
      (strcat
        "\n"
        (itoa index)
        ". "
        (h2c:field "name" module)
        " ["
        (h2c:field "id" module)
        "] 命令: "
        (h2c:commands-text (h2c:field "commands" module))
        " | 缩写: "
        (if (= alias "") "<无>" alias)
      )
    )
    (setq index (1+ index))
  )
  (if h2c:*diagnostics*
    (prompt "\n存在诊断记录，可在 H2CKEY 中选择查看。")
  )
  (princ)
)

(defun h2c:choose-module (/ number)
  (h2c:show-modules)
  (initget 6)
  (setq number (getint "\n输入模块序号 <取消>: "))
  (if (and number (<= number (length h2c:*modules*)))
    (nth (1- number) h2c:*modules*)
    nil
  )
)

(defun h2c:key-set (/ module alias)
  (setq module (h2c:choose-module))
  (if module
    (progn
      (setq alias (getstring T "\n输入新缩写 <取消>: "))
      (if (/= alias "")
        (if (h2c:set-alias module alias T)
          (prompt (strcat "\n缩写已设置为: " (strcase alias)))
        )
      )
    )
  )
  (princ)
)

(defun h2c:key-clear (/ module answer)
  (setq module (h2c:choose-module))
  (if module
    (if (= (h2c:field "alias" module) "")
      (prompt "\n该模块当前没有额外缩写。")
      (progn
        (initget "Y N")
        (setq answer (getkword "\n确认清除该缩写? [是(Y)/否(N)] <N>: "))
        (if (= answer "Y")
          (if (h2c:clear-alias module T)
            (prompt "\n缩写已清除。")
          )
        )
      )
    )
  )
  (princ)
)

(defun h2c:key-reset (/ answer module default all-ok)
  (initget "Y N")
  (setq answer (getkword "\n确认恢复全部默认缩写? [是(Y)/否(N)] <N>: "))
  (if (= answer "Y")
    (progn
      (setq all-ok T)
      (foreach module h2c:*modules*
        (if (h2c:clear-alias module T)
          (progn
            (setq default (h2c:field "default-alias" module))
            (if (/= default "")
              (if (not
                    (h2c:set-alias
                      (h2c:module-by-id (h2c:field "id" module))
                      default
                      T
                    )
                  )
                (setq all-ok nil)
              )
            )
          )
          (setq all-ok nil)
        )
      )
      (if all-ok
        (prompt "\n全部缩写已恢复为默认值。")
        (prompt "\n部分缩写未能重置，请查看诊断并重试。")
      )
    )
  )
  (princ)
)

(defun h2c:key-manager (/ choice done)
  (setq done nil)
  (while (not done)
    (initget "V S C R D X")
    (setq choice
      (getkword
        "\nH2C 快捷键 [查看(V)/设置(S)/清除(C)/重置(R)/诊断(D)/退出(X)] <V>: "
      )
    )
    (if (null choice) (setq choice "V"))
    (cond
      ((= choice "V") (h2c:show-modules))
      ((= choice "S") (h2c:key-set))
      ((= choice "C") (h2c:key-clear))
      ((= choice "R") (h2c:key-reset))
      ((= choice "D") (h2c:show-diagnostics))
      ((= choice "X") (setq done T))
    )
  )
  (princ)
)

(defun c:H2CKEY ()
  (h2c:key-manager)
  (princ)
)

(princ)
