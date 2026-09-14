"""
Checks that the frontend test suite can actually fail.

A suite that has only ever been seen passing is a suite nobody has verified. This reintroduces
each bug the tests were written to catch, runs them, and asserts the run FAILS - then puts the
file back. If a mutation survives, the test covering it is decorative and the script says so.

Run from the repository root:

    python scripts/ci/verify-frontend-tests.py

Not part of the CI pipeline. It rewrites source files while it runs, which is fine on a developer's
machine and a bad idea on a shared runner; and its value is in being run when a test is written,
not on every push.

One thing it has already caught: an early version of the theme mutation did not compile, because
TypeScript rejects returning a ThemePreference where a ResolvedTheme is required. The run "failed",
but the compiler had failed it, not the tests - which proved nothing about the suite. A mutation
must be something the compiler would happily accept.
"""

import io
import os
import re
import subprocess
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'frontend')
ROOT = os.path.normpath(ROOT)

MUTATIONS = [
    (
        'abandoned runs report a fabricated duration again',
        'src/app/features/workflows/run-list.ts',
        """                  @if (run.abandoned) {
                    <span
                      class="unknown"
                      title="The run was abandoned, so how long it ran is not known."
                      >&mdash;</span
                    >
                  } @else {
                    {{ duration(run) }}
                  }""",
        """                  {{ duration(run) }}""",
    ),
    (
        'an explicit theme choice stops overriding the OS',
        'src/app/core/theme.ts',
        """    const preference = this.preferenceState();
    return preference === 'system' ? this.system() : preference;""",
        """    return this.system();""",
    ),
    (
        'streamed text is committed only on the success path',
        'src/app/core/conversation.ts',
        """      this.commitStreamedText(assistant.id);

      this.abort = undefined;""",
        """      this.abort = undefined;""",
    ),
    (
        'every token rewrites the whole thread again',
        'src/app/core/conversation.ts',
        """        onToken: (token) => this.appendToken(token),""",
        """        onToken: (token) => {
          this.patch(assistant.id, (message) => (message.text += token));
          this.streamingText.update((text) => text + token);
        },""",
    ),
    (
        'the capability screen stops saying a role restriction is not a grant',
        'src/app/features/capabilities/capabilities.page.ts',
        """                      Only {{ row.allowedRoles.join(', ') }} &mdash; and only if they already hold
                      <span class="mono">{{ row.requiredPermission }}</span
                      >.""",
        """                      Restricted to {{ row.allowedRoles.join(', ') }}.""",
    ),
]


def read(path):
    return io.open(path, encoding='utf-8').read()


def write(path, text):
    io.open(path, 'w', encoding='utf-8', newline='\n').write(text)


def run_tests():
    result = subprocess.run(
        ['npx.cmd' if os.name == 'nt' else 'npx', 'ng', 'test', '--no-watch'],
        cwd=ROOT,
        capture_output=True,
        text=True,
        encoding='utf-8',
        errors='replace',
        timeout=900,
    )

    return result.returncode, (result.stdout or '') + (result.stderr or '')


def failing_tests(output):
    """The names vitest marked failed, with colour codes stripped."""
    plain = re.sub(r'\x1b\[[0-9;]*m', '', output)

    return [
        line.strip().lstrip('x').strip()
        for line in plain.splitlines()
        if line.strip().startswith('×')
    ]


def main():
    survivors = []

    for name, relative, original, replacement in MUTATIONS:
        path = os.path.join(ROOT, relative.replace('/', os.sep))
        before = read(path)

        if original not in before:
            print('SKIPPED   {0}\n          anchor no longer in {1}'.format(name, relative))
            survivors.append(name)
            continue

        write(path, before.replace(original, replacement, 1))

        try:
            code, output = run_tests()
        finally:
            write(path, before)

        if code == 0:
            print('SURVIVED  {0}\n          the suite passed on broken code'.format(name))
            survivors.append(name)
            continue

        caught = failing_tests(output)
        first = caught[0] if caught else '(build or test run failed; see output)'
        print('CAUGHT    {0}\n          by: {1}'.format(name, first))

    print()

    if survivors:
        print('UNCAUGHT MUTATIONS: {0}'.format(len(survivors)))
        for name in survivors:
            print('  - {0}'.format(name))
        return 1

    print('All {0} mutations were caught.'.format(len(MUTATIONS)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
