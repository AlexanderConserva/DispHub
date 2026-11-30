# Contributing

Thanks for helping. Bug reports and small, focused pull requests are the most useful contributions.

## Reporting bugs

Open an issue and paste the output of **About > Copy diagnostics**. It lists your displays, GPU support and
DispHub's state, which is usually what we need to reproduce a colour problem.

## Reporting security problems

If someone could misuse what you found, don't put it in an issue or pull request. Report it privately as described
in [SECURITY.md](SECURITY.md), so the fix can ship before the details are public.

## Translations

- Translate DispHub on [Weblate](https://hosted.weblate.org/engage/disphub/); no coding needed. See
  [docs/translating.md](docs/translating.md) for the style notes.

## Making changes

For anything bigger than a small fix, open an issue first so we can agree on the approach before you spend time
on it.

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Build and test:

   ```powershell
   dotnet build DispHub.slnx -c Release
   dotnet test --project tests/DispHub.Tests/DispHub.Tests.csproj
   dotnet format DispHub.slnx
   ```

   The build treats warnings as errors and CI checks formatting. CI also runs the tests with Turkish formats, to
   catch code that only works with English number formats and letter casing.
3. If you change the UI, run the app (`dotnet run --project src/DispHub`) and check it in light and dark mode.
4. Start every new `.cs` file with the two-line licence header used in the existing files; `dotnet format` adds it for you.

Where things live is described in [CLAUDE.md](CLAUDE.md), which doubles as the project guide for AI coding agents.

AI tools are welcome, as long as you design the change yourself and review every line they write. A pull request
you can't explain won't be merged.

## Commits and pull requests

- Commit messages and pull request titles follow [Conventional Commits](https://www.conventionalcommits.org) with
  one of these types: `feat`, `fix`, `perf`, `refactor`, `test`, `docs`, `build`, `ci` or `chore`. For example
  `fix: keep hotkeys registered after renaming a profile`. Imperative mood, 72 characters at most, no full stop.
- One topic per pull request: one fix, one feature or one improvement. If an audit or clean-up turns up several
  things, open a pull request for each. Small ones are reviewed sooner and can each be reverted on their own.
- Keep the description short: one to three sentences on what changed and why, then a `Testing:` line saying how
  you checked it. Add a screenshot for visible changes. No headings or long lists.
- Pull requests are squash-merged, so the title becomes the commit message on `main`; a check confirms its format.
  They can be merged once the build, tests and checks pass. On your first pull request, GitHub waits for a
  maintainer to start them.

## Licensing of contributions

DispHub is licensed under GPL-3.0-or-later and is also sold through the Microsoft Store. Before your first pull
request is merged, a bot asks you to agree to the [contributor licence agreement](docs/CLA.md) by leaving a
comment; translators accept it in Weblate. You keep the copyright in your work; the agreement lets DispHub ship
it in the Store too.
