//! The vault (companions spec, Memory; ROADMAP P9 slice 4, step 4): memory as Markdown for Obsidian, at
//! `~/.local/state/zr/vault/`, rewritten from the database after every change, so it never holds anything memory
//! doesn't (forgetting removes it here too). One note per subject, its claims as lines that end in a block id
//! (`^c12`) and link the episodes behind them; one note per episode, linking back to the subjects it bears out, so
//! Obsidian's graph shows who is connected through what; `Memory.md` for the rolling summary, commitments and
//! appraisals. Read-only (spec, open question 4): notes are written 0444 and edits go through Claude.
//! Obsidian's own `.obsidian/` folder, and anything not a note, are left alone.

use std::collections::BTreeMap;
use std::os::unix::fs::PermissionsExt;
use std::path::{Path, PathBuf};

use super::*;

struct Episode {
    id: i64,
    at: String,
    summary: String,
    salience: f64,
    tags: String,
    state: Option<String>,
    draft: bool,
}

struct Commitment {
    id: i64,
    who: String,
    what: String,
    status: String,
    due: Option<String>,
    evidence: Option<i64>,
}

const HEADER: &str = "*Written by zr-host from memory; read-only. Changes go through Claude.*";

/// `$XDG_STATE_HOME/zr/vault`, or `~/.local/state/zr/vault`.
pub fn dir() -> Option<PathBuf> {
    std::env::var_os("XDG_STATE_HOME")
        .map(PathBuf::from)
        .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".local/state")))
        .map(|d| d.join("zr/vault"))
}

/// A subject's note name: Obsidian can't have `:` and a few others in one (`pet:fox` is `pet-fox`).
fn note(subject: &str) -> String {
    subject
        .chars()
        .map(|c| {
            if "*\"\\/<>:|?#^[]".contains(c) {
                '-'
            } else {
                c
            }
        })
        .collect()
}

fn link(subject: &str) -> String {
    let n = note(subject);
    if n == subject {
        format!("[[{n}]]")
    } else {
        format!("[[{n}|{subject}]]")
    }
}

impl Memory {
    /// Rewrite the vault; a failure is logged, never passed on (the database is what matters).
    pub fn write_vault(&self) {
        let Some(dir) = dir() else { return };
        if let Err(e) = self.vault(unix_ms()).and_then(|notes| sync(&dir, &notes)) {
            println!("memory: vault not written: {e:#}");
        }
    }

    /// Every note, by its path in the vault.
    fn vault(&self, now: i64) -> anyhow::Result<BTreeMap<PathBuf, String>> {
        let mut notes = BTreeMap::new();
        let claims = self.claims(now, "1", &[])?;
        let mut subjects: Vec<&str> = claims.iter().map(|c| c.subject.as_str()).collect();
        subjects.sort();
        subjects.dedup();
        // An object that names another subject links to it.
        let object = |c: &Claim| -> String {
            match subjects.iter().find(|s| s.eq_ignore_ascii_case(&c.object)) {
                Some(s) => link(s),
                None => c.object.clone(),
            }
        };
        let line = |c: &Claim| -> String {
            let not = if c.polarity < 0 { "not " } else { "" };
            let scope = if c.scope.is_empty() {
                String::new()
            } else {
                format!(" ({})", c.scope)
            };
            let mut tags = format!("{:.2} {}", c.confidence, c.source);
            if c.pinned {
                tags += ", pinned";
            }
            if c.sensitive {
                tags += ", sensitive";
            }
            if !matches!(c.status.as_str(), "active") {
                tags += &format!(", {}", c.status);
            }
            let evidence: Vec<String> = c.evidence.iter().map(|e| format!("[[e{e}]]")).collect();
            let text = format!(
                "{not}{} {}{scope}",
                c.predicate.replace('_', " "),
                object(c)
            );
            let text = if matches!(c.status.as_str(), "superseded" | "retracted") {
                format!("~~{text}~~")
            } else {
                text
            };
            format!("- {text} · {tags} · {} ^c{}", evidence.join(" "), c.id)
        };

        for subject in &subjects {
            let mine: Vec<&Claim> = claims.iter().filter(|c| c.subject == *subject).collect();
            let mut text = format!("# {subject}\n{HEADER}\n");
            let mut section = |title: &str, keep: &dyn Fn(&Claim) -> bool| {
                let lines: Vec<String> = mine
                    .iter()
                    .copied()
                    .filter(|c| keep(c))
                    .map(&line)
                    .collect();
                if !lines.is_empty() {
                    text += &format!("\n## {title}\n{}\n", lines.join("\n"));
                }
            };
            let believed = |c: &Claim| c.status == "active";
            for (class, title) in [
                (Class::Identity, "Who"),
                (Class::Value, "Values and tensions"),
                (Class::Preference, "Preferences"),
                (Class::Tendency, "Tendencies"),
                (Class::Goal, "Goals"),
                (Class::Boundary, "Boundaries"),
                (Class::Other, "Other"),
            ] {
                section(title, &|c| believed(c) && Class::of(&c.predicate) == class);
            }
            section("Open questions", &|c| {
                matches!(c.status.as_str(), "hypothesis" | "disputed")
            });
            section("History", &|c| {
                matches!(c.status.as_str(), "superseded" | "retracted")
            });
            notes.insert(PathBuf::from(format!("{}.md", note(subject))), text);
        }

        let episodes: Vec<Episode> = self
            .db
            .prepare(
                "SELECT id, datetime(at / 1000, 'unixepoch', 'localtime'), summary, salience, tags, user_state, draft
                 FROM episodes",
            )?
            .query_map([], |r| {
                Ok(Episode {
                    id: r.get(0)?,
                    at: r.get(1)?,
                    summary: r.get(2)?,
                    salience: r.get(3)?,
                    tags: r.get(4)?,
                    state: r.get(5)?,
                    draft: r.get(6)?,
                })
            })?
            .collect::<Result<_, _>>()?;
        let commitments: Vec<Commitment> = self
            .db
            .prepare(
                "SELECT id, who, what, status, date(due / 1000, 'unixepoch', 'localtime'), evidence
                 FROM commitments ORDER BY status != 'open', made_at",
            )?
            .query_map([], |r| {
                Ok(Commitment {
                    id: r.get(0)?,
                    who: r.get(1)?,
                    what: r.get(2)?,
                    status: r.get(3)?,
                    due: r.get(4)?,
                    evidence: r.get(5)?,
                })
            })?
            .collect::<Result<_, _>>()?;
        let commitment = |k: &Commitment| -> String {
            let due = k
                .due
                .as_ref()
                .map(|d| format!(", by {d}"))
                .unwrap_or_default();
            let from = k
                .evidence
                .map(|e| format!(" · [[e{e}]]"))
                .unwrap_or_default();
            format!(
                "- k{} {}: {} ({}{due}){from}",
                k.id,
                link(&k.who),
                k.what,
                k.status
            )
        };
        for Episode {
            id,
            at,
            summary,
            salience,
            tags,
            state,
            draft,
        } in &episodes
        {
            let tags: Vec<String> = serde_json::from_str(tags).unwrap_or_default();
            let draft = if *draft { " (draft)" } else { "" };
            let mut text = format!(
                "# e{id} · {at}{draft}\n{HEADER}\n\n{summary}\n\n- salience {salience:.1}{}\n",
                if tags.is_empty() {
                    String::new()
                } else {
                    format!(" · tags: {}", tags.join(", "))
                }
            );
            if let Some(state) = state
                .as_deref()
                .and_then(|s| serde_json::from_str::<Value>(s).ok())
            {
                let part = |k: &str| state.get(k).map(|v| format!("{k} {v}"));
                let said: Vec<String> = ["valence", "energy", "note"]
                    .iter()
                    .filter_map(|k| part(k))
                    .collect();
                text += &format!("- the user then: {}\n", said.join(", "));
            }
            let borne: Vec<String> = claims
                .iter()
                .filter(|c| c.evidence.contains(id))
                .map(|c| {
                    format!(
                        "- {} [[{}#^c{}|c{}]] {}",
                        link(&c.subject),
                        note(&c.subject),
                        c.id,
                        c.id,
                        c.text
                    )
                })
                .collect();
            if !borne.is_empty() {
                text += &format!("\n## Bears out\n{}\n", borne.join("\n"));
            }
            let made: Vec<String> = commitments
                .iter()
                .filter(|k| k.evidence == Some(*id))
                .map(&commitment)
                .collect();
            if !made.is_empty() {
                text += &format!("\n## Commitments\n{}\n", made.join("\n"));
            }
            notes.insert(PathBuf::from(format!("episodes/e{id}.md")), text);
        }

        let mut text = format!("# Memory\n{HEADER}\n");
        let summaries: Vec<(String, String)> = self
            .db
            .prepare(
                "SELECT period, text FROM summaries ORDER BY CASE period WHEN 'now' THEN 0 WHEN 'week' THEN 1 \
                 WHEN 'month' THEN 2 ELSE 3 END",
            )?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
            .collect::<Result<_, _>>()?;
        if !summaries.is_empty() {
            text += "\n## Lately\n";
            for (period, t) in summaries {
                text += &format!("- **{period}**: {t}\n");
            }
        }
        if !subjects.is_empty() {
            let all: Vec<String> = subjects.iter().map(|s| link(s)).collect();
            text += &format!("\n## Subjects\n{}\n", all.join(" · "));
        }
        if !commitments.is_empty() {
            let all: Vec<String> = commitments.iter().map(&commitment).collect();
            text += &format!("\n## Commitments\n{}\n", all.join("\n"));
        }
        let appraisals: Vec<(String, String, f64, String)> = self
            .db
            .prepare(
                "SELECT dimension, date(at / 1000, 'unixepoch', 'localtime'), value, reasons FROM appraisals
                 ORDER BY dimension, at",
            )?
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)))?
            .collect::<Result<_, _>>()?;
        if !appraisals.is_empty() {
            text += "\n## Appraisals (my style with the user, never my effort or honesty)\n";
            for (dim, at, value, reasons) in appraisals {
                let reasons: Vec<String> = serde_json::from_str::<Vec<String>>(&reasons)
                    .unwrap_or_default()
                    .iter()
                    .map(|r| {
                        match (
                            r.strip_prefix('c'),
                            claims.iter().find(|c| format!("c{}", c.id) == *r),
                        ) {
                            (Some(_), Some(c)) => format!("[[{}#^{r}|{r}]]", note(&c.subject)),
                            _ => format!("[[{r}]]"),
                        }
                    })
                    .collect();
                text += &format!("- {at} {dim} {value:+.1} · {}\n", reasons.join(" "));
            }
        }
        notes.insert(PathBuf::from("Memory.md"), text);
        Ok(notes)
    }
}

/// Make the vault's notes these: changed ones replaced whole (a temporary file renamed over, so Obsidian never
/// reads half a note), unchanged ones left, notes no longer there removed. Only `.md` files at the top and in
/// `episodes/`; nothing else is touched.
fn sync(dir: &Path, notes: &BTreeMap<PathBuf, String>) -> anyhow::Result<()> {
    std::fs::create_dir_all(dir.join("episodes"))?;
    for (rel, text) in notes {
        let path = dir.join(rel);
        if std::fs::read_to_string(&path).ok().as_deref() == Some(text.as_str()) {
            continue;
        }
        let tmp = path.with_extension("md.tmp");
        let _ = std::fs::remove_file(&tmp);
        std::fs::write(&tmp, text)?;
        std::fs::set_permissions(&tmp, std::fs::Permissions::from_mode(0o444))?;
        std::fs::rename(&tmp, &path)?;
    }
    for sub in ["", "episodes"] {
        for entry in std::fs::read_dir(dir.join(sub))? {
            let path = entry?.path();
            let rel = Path::new(sub).join(path.file_name().unwrap_or_default());
            if path.extension().is_some_and(|e| e == "md") && !notes.contains_key(&rel) {
                std::fs::remove_file(&path)?;
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::memory::tests::{T0, c, ep, store};

    #[test]
    fn notes_link_subjects_and_episodes_and_go_when_forgotten() {
        let mut m = store();
        let (e1, e2) = (
            ep(&m, "a", "the user named the fox"),
            ep(&m, "b", "played fetch"),
        );
        let name = m
            .claim(T0, &c("pet:fox", "named", "Ember", Source::Stated, &[e1]))
            .unwrap();
        let likes = m
            .claim(T0, &c("user", "likes", "pet:fox", Source::Stated, &[e2]))
            .unwrap();
        m.commit(T0, "claude", "call it Ember", None, Some(e1))
            .unwrap();
        m.appraise(T0, "rapport", 0.5, &[format!("c{}", likes.id)])
            .unwrap();
        let notes = m.vault(T0).unwrap();
        let fox = &notes[Path::new("pet-fox.md")];
        assert!(
            fox.contains(&format!(
                "- named Ember · 0.95 stated · [[e{e1}]] ^c{}",
                name.id
            )),
            "{fox}"
        );
        let user = &notes[Path::new("user.md")];
        assert!(user.contains("likes [[pet-fox|pet:fox]]"), "{user}");
        let ep1 = &notes[&PathBuf::from(format!("episodes/e{e1}.md"))];
        assert!(
            ep1.contains(&format!(
                "[[pet-fox|pet:fox]] [[pet-fox#^c{0}|c{0}]]",
                name.id
            )),
            "{ep1}"
        );
        assert!(ep1.contains("k1 [[claude]]: call it Ember (open)"), "{ep1}");
        let index = &notes[Path::new("Memory.md")];
        assert!(
            index.contains(&format!("rapport +0.5 · [[user#^c{0}|c{0}]]", likes.id)),
            "{index}"
        );

        let dir = std::env::temp_dir().join(format!("zr-vault-test-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(dir.join(".obsidian")).unwrap();
        std::fs::write(dir.join(".obsidian/app.json"), "{}").unwrap();
        sync(&dir, &notes).unwrap();
        assert!(dir.join("pet-fox.md").exists());
        let mode = std::fs::metadata(dir.join("user.md"))
            .unwrap()
            .permissions()
            .mode();
        assert_eq!(mode & 0o777, 0o444);

        m.forget(Forget::Episode(e1)).unwrap();
        sync(&dir, &m.vault(T0).unwrap()).unwrap();
        assert!(
            !dir.join("pet-fox.md").exists(),
            "its only claim went with the episode"
        );
        assert!(!dir.join(format!("episodes/e{e1}.md")).exists());
        assert!(dir.join(format!("episodes/e{e2}.md")).exists());
        let index = std::fs::read_to_string(dir.join("Memory.md")).unwrap();
        assert!(!index.contains("Ember"), "{index}");
        assert!(
            dir.join(".obsidian/app.json").exists(),
            "Obsidian's own files are left alone"
        );
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
