# Task template

Each task is a file in the `tasks/` folder of the documents folder (see "Documents of this repository"), named `NNN-short-title.md`, where NNN is the next number after the existing ones, with three digits. A task must be detailed enough for a newly launched agent to carry it out without further investigation.

The headings and the field values are kept in Portuguese, because the documents are written in pt-PT and the Orchestrator reads the `status` values.

```markdown
---
id: 012
title: Autenticação Shibboleth
status: pronta            # por-detalhar | pronta | bloqueada
priority: média           # alta | média | baixa
type: feature             # feature | bug | refactor | docs
area: Backend
created: 2026-11-03
updated: 2026-11-03
---

## Objectivo
O que tem de existir no fim, numa frase.

## Porquê
Contexto de negócio. Ajuda a decidir casos que a task não prevê.

## Âmbito
- Inclui: ...
- Não inclui: ...

## Onde mexer
Projectos, ficheiros e classes relevantes, e código existente a reutilizar
(por exemplo, "seguir o padrão da autenticação Azure em `Auth/AzureAuth.cs`").

## Abordagem sugerida
Passos, se já houver uma ideia.

## Critérios de aceitação
- [ ] Verificáveis e concretos, nada como "funciona bem".

## Como verificar
Comandos e passos manuais para confirmar.

## Dependências / riscos / perguntas em aberto
```

- `status: por-detalhar`: the task is only an idea and cannot be assigned for execution.
- `status: bloqueada`: the task is detailed but depends on something else (another task, a decision, access to a resource). The reason is stated in the last section.
- Tasks contain no execution data (agent, model, session, logs).
