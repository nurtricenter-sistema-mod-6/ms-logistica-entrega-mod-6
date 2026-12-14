// Conventional Commits en español (CLAUDE.md §4): `<tipo>(<alcance>): <resumen>` en imperativo y sin punto final.
// Mensajes que git genera para sus propios flujos y que se dejan pasar.
const mensajesDeGit = [
	/^(amend|fixup|squash)! /,
	/^Merge (branch|remote-tracking branch|tag|pull request|commit) .+/,
	/^(Revert|Reapply) ".+"\r?\n\r?\nThis reverts commit [0-9a-f]{7,40}/,
];

export default {
	extends: ['@commitlint/config-conventional'],
	defaultIgnores: false,
	ignores: mensajesDeGit.map((patron) => (mensaje) => patron.test(mensaje)),
};
