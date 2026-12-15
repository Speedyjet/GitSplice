# Ручная проверка GitSplice

## 1. Песочница

Запустите `tools\create-sandbox.cmd` (нужен Git for Windows). Он создаст на рабочем столе папку
`GitSplice-Sandbox` с репозиторием `game`, локальным «сервером» и двумя worktree. Повторный запуск
пересоздаёт песочницу с нуля — ломайте её смело.

Откройте в GitSplice папку `Desktop\GitSplice-Sandbox\game`.

Что в ней есть:

| Что | Для чего |
|---|---|
| `main` на 1 коммит впереди и на 1 позади `origin/main` | Pull, затем Push |
| `feature/conflict` меняет ту же строку, что и `main` | конфликт при rebase |
| `feature/duel`: WIP, опечатка, лишний коммит, `fixup!` | interactive rebase |
| `feature/duel-base` внутри `feature/duel` | `--update-refs` (стек веток) |
| worktree `hotfix-lap-counter` с незакоммиченным изменением | worktree |
| worktree `feature-conflict` | конфликт внутри worktree |
| stash «Engine tuning I am not sure about» | stash |
| «Experimental turbo (lost on purpose)» — коммит без ветки | reflog |
| в `engine.cs` изменены 4 строки, `ideas.txt` новый | stage по строкам |

## 2. Сценарии

Отмечайте ✅ / ❌. При ❌ пришлите скриншот и последние записи из Help → Open error log folder → `gitsplice.log`.

### Установка
- [ ] Установщик ставится без прав администратора, ярлык в «Пуске» есть
- [ ] Правый клик по папке → «Открыть в GitSplice» открывает её
- [ ] «Приложения → GitSplice → Удалить» убирает программу и пункт меню
- [ ] Свойства `GitSplice.exe` → «Цифровые подписи» → `Speedyjet (GitSplice)`

### Изменения и коммит
- [ ] `engine.cs`: включите «Side by side», выделите только строку `friction`, нажмите `S` — в STAGED ровно она, на своём месте
- [ ] Выделите строку `nitro` в staged-диффе и нажмите `U` — она вернулась в unstaged
- [ ] «Discard lines» на строке `topSpeed` возвращает старое значение
- [ ] Commit (Ctrl+Enter), затем «Amend last commit» меняет сообщение

### Pull / Push
- [ ] Pull (rebase) — коммит «Add credits to README» появился, ваш коммит поверх
- [ ] Push проходит; после следующего interactive rebase Push предлагает force-with-lease

### Interactive rebase (`feature/duel`)
- [ ] Двойной клик по `feature/duel` → правый клик по «Duel mode skeleton» → Interactive rebase from here
- [ ] `WIP` → squash, `add winnr field` → reword «Add winner field», `debug notes` → drop, `fixup!` перетащить под «Duel mode skeleton» → fixup
- [ ] Сообщение объединённого коммита редактируется справа
- [ ] После rebase история чистая, `notes.txt` нет, `feature/duel-base` переехал вместе с веткой
- [ ] Быстрые действия с графа: Reword, Move up/down, Drop — каждое работает
- [ ] Edit (stop here): баннер появился, Amend + Continue завершает rebase

### Конфликт
- [ ] Двойной клик по worktree `feature-conflict` → правый клик по `main` → «Rebase current branch onto this»
- [ ] Появилось окно про конфликт и жёлтый баннер
- [ ] Двойной клик по `engine.cs` в CONFLICTS → «Ours, then theirs» → Save & mark resolved → Continue
- [ ] Abort в другой раз возвращает всё как было

### Worktree
- [ ] В списке видно `~1` у `hotfix-lap-counter` и «REBASING», если там идёт rebase
- [ ] «Worktree +» с новой веткой — GitSplice переключился в него
- [ ] Remove у worktree с изменениями предупреждает о потере
- [ ] Двойной клик по ветке, занятой другим worktree, предлагает перейти туда

### История, blame, reflog
- [ ] Правый клик по `engine.cs` → History / blame: список коммитов, дифф, вкладка Blame
- [ ] Двойной клик по строке blame выделяет её коммит
- [ ] Reflog → «Only commits that are not on any branch» → «Experimental turbo» → Restore as new branch
- [ ] Reset hard на 2 коммита назад → Reflog → «Undo to this point» возвращает

### Stash и прочее
- [ ] Stash → Apply / Pop / Drop работают
- [ ] Merge, Cherry-pick, Revert, Tag here, Copy SHA
- [ ] Консоль внизу: `log --oneline -5` выводит результат

### GitHub (на настоящем репозитории, например GitSplice)
- [ ] Раздел PULL REQUESTS загружается (если нет — 🔑 и пустое поле)
- [ ] GitHub → Create pull request для тестовой ветки
- [ ] Окно PR: описание, файлы с диффом, новый комментарий
- [ ] «Open in new worktree» создаёт `pr/N` в отдельной папке
- [ ] Merge (squash) на GitHub и Fetch после него
