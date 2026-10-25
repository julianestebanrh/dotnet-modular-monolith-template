// Validate the union, not just the MJML sources: an orphan in any of the three sets is an error.
export function templateNames(groups) {
  const names = [...new Set([...groups.values()].flat())].sort();
  if (names.length === 0) throw new Error('No email templates found.');
  for (const name of names) {
    if (!/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(name)) throw new Error(`Invalid template name: ${name}`);
    for (const [kind, entries] of groups) {
      if (!entries.includes(name)) throw new Error(`Orphan email template: ${name} is missing .${kind}`);
    }
  }
  return names;
}
