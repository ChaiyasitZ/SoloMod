; Refers to g_world relative to the instruction, as compiled games do. The linker fills in the displacement.
; Nothing calls this. It is only there to be found by an AOB pattern.
EXTERN g_world:QWORD

.code

WorldPointerStub PROC
    mov rax, QWORD PTR [g_world]
    test rax, rax
    ret
    DB 0Fh, 1Fh, 84h, 00h, 0EFh, 0BEh, 0ADh, 0DEh ; makes the pattern unique
WorldPointerStub ENDP

END
