# Code style

These rules apply to all C# code in this repository.

## No async void

Never write `async void`. That includes async lambdas passed to events (`x.Click += async (_, _) => ...`), which are async void too.

Write `async Task` methods instead. Start them from event handlers through a helper that observes failures:

- In the app, use `Log.Start(work, what)`. It logs a failure as "*what* failed: ...".
- Elsewhere, use `BackgroundWork.Start(work, failed)` from AppWindowManager.Shared.

```csharp
_checkItem.Click += (_, _) => Log.Start(CheckForUpdatesAsync, "Checking for updates");
```

## No inline if

Never put the body of an `if`, `else`, `for`, `foreach` or `while` on the same line as its condition, including inside lambdas.

A body of one line goes on the next line, indented, without braces. Use braces only when the body has more than one line.

```csharp
if (_busy)
    return;

if (_busy)
{
    _pendingApply = reason;
    return;
}
```

Ternaries (`a ? b : c`) are fine.

## Use var

Declare local variables with `var` wherever C# allows it. That covers:

- plain locals
- `for` and `foreach` variables
- `using` declarations
- `out var`
- `var p = new Point(...)`, rather than `Point p = new(...)`

Split `int a = 0, b = 0;` into one `var` line per variable. Give a literal the right type rather than naming the type: `var score = 200.0;`, not `double score = 200;`.

Keep the explicit type only where `var` can't be used: a local set to `null`, declared without a value, or set from a collection expression (`string[] folders = [...]`).

## Method order

Order a class's methods by visibility. Keep each group in its existing order.

1. public, including explicit interface implementations
2. internal
3. protected internal
4. protected
5. private protected
6. private

`Dispose` is always the last method in the class. This includes `Dispose(bool)` and `DisposeAsync`.

Fields, properties, constructors and nested types stay where they are. Don't add topic section headers (`// ---- Updates ----`) that would group methods of different visibility.
