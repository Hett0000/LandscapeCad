;;; h2c_diagnostics.lsp
;;; In-memory diagnostics for the current load session.

(defun h2c:diagnostics-reset ()
  (setq h2c:*diagnostics* nil
        h2c:*load-failed* 0
        h2c:*load-skipped* 0)
)

(defun h2c:record-diagnostic (level source stage message)
  (setq h2c:*diagnostics*
    (append
      h2c:*diagnostics*
      (list
        (list
          (cons "level" level)
          (cons "source" source)
          (cons "stage" stage)
          (cons "message" message)
        )
      )
    )
  )
)

(defun h2c:record-error (source stage message)
  (h2c:record-diagnostic "ERROR" source stage message)
)

(defun h2c:record-warning (source stage message)
  (h2c:record-diagnostic "WARN" source stage message)
)

(defun h2c:show-diagnostics (/ item)
  (if h2c:*diagnostics*
    (progn
      (prompt "\nH2C 诊断记录:")
      (foreach item h2c:*diagnostics*
        (prompt
          (strcat
            "\n["
            (cdr (assoc "level" item))
            "] "
            (cdr (assoc "source" item))
            " / "
            (cdr (assoc "stage" item))
            ": "
            (cdr (assoc "message" item))
          )
        )
      )
    )
    (prompt "\n当前会话没有诊断记录。")
  )
  (princ)
)

(princ)
