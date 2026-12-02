-- Dev-only theme history for F-10/F-11 (página Análises), for the first two active patients (by name) of
-- every non-test provider (emails not ending in @test.local). Adds 12 signed DAP notes, one every 30 days
-- from ~11 months ago, each tagged by the provider with an exact passage, so the patient passes the
-- 6-signed-session minimum and the grid has lanes, a parent with children (Trabalho), co-occurrence and a
-- theme that stops being recorded (Sono, notes 1-8 only — useful later for F-12):
--   sono                     1-8        ansiedade                 5-12
--   sobrecarga_jornada       1,2,4,5,7  conflito_no_trabalho      3,6     (children of Trabalho)
--   familia                  2,6,9,11   luto                      10-12   saudade_desenraizamento 9,12
-- Also monthly PHQ-9 scores (18 down to 7) and a fictitious treatment (Sertralina 50mg, dose change to 100mg,
-- stop) for F-13, a treatment plan with three objectives and two follow-ups (one open, one resumed) for F-14, and
-- four recorded patient quotes (notes 2, 4, 6 and 11, each with an exact passage and its theme) for F-15.
-- Every person and event is fictitious. Idempotent: a patient that already has these notes is skipped.
-- Never run outside a local development database.
--   docker exec -i <postgres-container> sh -c 'PGPASSWORD=$POSTGRES_PASSWORD psql -v ON_ERROR_STOP=1 -U postgres -d anamnysdb' < dev-seed/analysis-samples.sql

BEGIN;

DO $$
DECLARE
  marker constant text := 'Seed de análise (exemplo)';
  t record;
  crp text;
  i int;
  at timestamptz;
  note_id uuid;
  content text;
  ph record;
  ref_id uuid;
  pos int;
BEGIN
  CREATE TEMP TABLE plan (code text, phrase text, notes int[]) ON COMMIT DROP;
  INSERT INTO plan VALUES
    ('sono', 'acorda várias vezes durante a noite', ARRAY[1,2,3,4,5,6,7,8]),
    ('sobrecarga_jornada', 'jornada de trabalho longa', ARRAY[1,2,4,5,7]),
    ('conflito_no_trabalho', 'discussão com o colega de equipe', ARRAY[3,6]),
    ('ansiedade', 'aperto no peito antes de reuniões', ARRAY[5,6,7,8,9,10,11,12]),
    ('familia', 'conversa difícil com a mãe', ARRAY[2,6,9,11]),
    ('luto', 'falecimento da tia', ARRAY[10,11,12]),
    ('saudade_desenraizamento', 'saudade da cidade natal', ARRAY[9,12]);

  FOR t IN
    SELECT p."Id" AS patient_id, p."ProviderId" AS provider_id
    FROM (
      SELECT p.*, row_number() OVER (PARTITION BY p."ProviderId" ORDER BY p."LastName", p."FirstName", p."Id") AS rn
      FROM "Patients" p
      JOIN "Providers" pr ON pr."Id" = p."ProviderId"
      WHERE pr."Email" NOT LIKE '%@test.local' AND p."ArchivedAt" IS NULL AND p."DiscardedAt" IS NULL
        AND (p."FirstName", p."LastName") NOT IN (('Rodrigo', 'Teixeira'), ('Marina', 'Coelho'))
    ) p
    WHERE p.rn <= 2
      AND NOT EXISTS (SELECT 1 FROM "Notes" n WHERE n."PatientId" = p."Id" AND n."RawTranscript" LIKE marker || '%')
  LOOP
    SELECT coalesce(nullif(concat_ws(' ', CASE WHEN pr."CouncilType" = 'CREFITO' THEN 'CREFITO' END, concat_ws('/', pr."CouncilNumber", pr."CouncilState")), ''), '00000/00')
      INTO crp FROM "Providers" pr WHERE pr."Id" = t.provider_id;

    FOR i IN 1..12 LOOP
      at := now() - make_interval(days => 350 - (i - 1) * 30);
      SELECT 'Relata que ' || string_agg(pl.phrase, '; ' ORDER BY pl.code) || '.'
        INTO content FROM plan pl WHERE i = ANY (pl.notes);

      INSERT INTO "Notes" ("PatientId","ProviderId","Status","InputMode","Format","RawTranscript","SignedAt","SignedByCrp","StructureStatus","CreatedAt","UpdatedAt")
      VALUES (t.patient_id, t.provider_id, 'Signed', 'Text', 'DAP', marker || ' ' || i || '. ' || content,
              at, crp, 'done', at - interval '1 hour', at)
      RETURNING "Id" INTO note_id;
      INSERT INTO "NoteSections" ("NoteId","Key","Content","Position","GeneratedAt") VALUES
        (note_id, 'data', content, 0, at),
        (note_id, 'assessment', 'Sessão de acompanhamento (exemplo).', 1, at),
        (note_id, 'plan', 'Manter acompanhamento (exemplo).', 2, at);

      FOR ph IN SELECT pl.code, pl.phrase FROM plan pl WHERE i = ANY (pl.notes) LOOP
        pos := strpos(content, ph.phrase) - 1;
        INSERT INTO "ExcerptRefs" ("SourceType","SourceId","OffsetStart","OffsetEnd","DatedAt","ProviderId","SectionKey","Quote","Kind")
        VALUES ('note', note_id, pos, pos + length(ph.phrase), at, t.provider_id, 'data', ph.phrase, 'exact')
        RETURNING "Id" INTO ref_id;
        INSERT INTO "ThemeTags" ("NoteId","TermId","ExcerptRefId","CreatedBy","AddedById","CreatedAt")
        SELECT note_id, tt."Id", ref_id, 'human', t.provider_id, at
        FROM "ThemeTerms" tt JOIN "ThemeVocabularies" v ON v."Id" = tt."VocabularyId" AND v."Active"
        WHERE tt."Code" = ph.code;
      END LOOP;
    END LOOP;
  END LOOP;
END $$;

-- F-13: monthly PHQ-9 applications and one treatment with a dose change and a stop, for the same patients.
-- Skipped for a patient that already has the "Sertralina (exemplo)" treatment.
DO $$
DECLARE
  t record;
  i int;
  tid uuid;
  phq uuid;
  scores int[] := ARRAY[18,17,16,15,13,12,12,10,9,9,8,7];
BEGIN
  SELECT "Id" INTO phq FROM "Instruments" WHERE lower(replace("Code", '-', '')) = 'phq9' LIMIT 1;
  IF phq IS NULL THEN RAISE NOTICE 'PHQ-9 not in the catalog; scale samples skipped'; END IF;
  FOR t IN
    SELECT DISTINCT n."PatientId" AS patient_id, n."ProviderId" AS provider_id
    FROM "Notes" n
    WHERE n."RawTranscript" LIKE 'Seed de análise (exemplo)%'
      AND NOT EXISTS (SELECT 1 FROM "MedicationEntries" m WHERE m."PatientId" = n."PatientId" AND m."Drug" = 'Sertralina (exemplo)')
  LOOP
    tid := gen_random_uuid();
    INSERT INTO "MedicationEntries" ("PatientId","Drug","Dose","Posology","StartedOn","EndedOn","TreatmentId") VALUES
      (t.patient_id, 'Sertralina (exemplo)', '50mg', '1x/dia pela manhã', current_date - 320, current_date - 200, tid),
      (t.patient_id, 'Sertralina (exemplo)', '100mg', '1x/dia pela manhã', current_date - 199, current_date - 60, tid);
    IF phq IS NOT NULL THEN
      FOR i IN 1..12 LOOP
        INSERT INTO "ScaleApplications" ("PatientId","InstrumentId","Score","AppliedAt","AppliedBy")
        VALUES (t.patient_id, phq, scores[i], now() - make_interval(days => 350 - (i - 1) * 30), t.provider_id);
      END LOOP;
    END IF;
  END LOOP;
END $$;

-- F-14: a treatment plan with three objectives (two linked to a theme, one without) and two follow-ups, for the
-- same patients. Skipped for a patient that already has the "Regularizar o sono (exemplo)" objective.
--   Sono (notes 1-8) is silent since note 8; Ansiedade (notes 5-12) is recent; the third objective has no theme.
--   Follow-up on note 9 stays open; the one on note 6 was resumed on note 8.
DO $$
DECLARE
  t record;
  plan_id uuid;
  n6 record;
  n8 record;
  n9 record;
BEGIN
  FOR t IN
    SELECT DISTINCT n."PatientId" AS patient_id, n."ProviderId" AS provider_id
    FROM "Notes" n
    WHERE n."RawTranscript" LIKE 'Seed de análise (exemplo)%'
      AND NOT EXISTS (
        SELECT 1 FROM "PlanObjectives" o JOIN "TreatmentPlans" tp ON tp."Id" = o."PlanId"
        WHERE tp."PatientId" = n."PatientId" AND o."Description" = 'Regularizar o sono (exemplo)')
  LOOP
    SELECT "Id" INTO plan_id FROM "TreatmentPlans"
      WHERE "PatientId" = t.patient_id AND "ClosedAt" IS NULL ORDER BY "CreatedAt" DESC LIMIT 1;
    IF plan_id IS NULL THEN
      plan_id := gen_random_uuid();
      INSERT INTO "TreatmentPlans" ("Id","PatientId","CreatedAt") VALUES (plan_id, t.patient_id, now() - interval '340 days');
    END IF;

    INSERT INTO "PlanObjectives" ("PlanId","Description","TermId","CreatedAt")
    SELECT plan_id, o.description,
           (SELECT tt."Id" FROM "ThemeTerms" tt JOIN "ThemeVocabularies" v ON v."Id" = tt."VocabularyId" AND v."Active"
            WHERE tt."Code" = o.code),
           now() - interval '340 days'
    FROM (VALUES ('Regularizar o sono (exemplo)', 'sono'),
                 ('Reduzir a ansiedade antes de reuniões (exemplo)', 'ansiedade'),
                 ('Fortalecer a rede de apoio (exemplo)', NULL)) AS o(description, code);

    SELECT n."Id", n."SignedAt" INTO n6 FROM "Notes" n
      WHERE n."PatientId" = t.patient_id AND n."RawTranscript" LIKE 'Seed de análise (exemplo) 6. %';
    SELECT n."Id", n."SignedAt" INTO n8 FROM "Notes" n
      WHERE n."PatientId" = t.patient_id AND n."RawTranscript" LIKE 'Seed de análise (exemplo) 8. %';
    SELECT n."Id", n."SignedAt" INTO n9 FROM "Notes" n
      WHERE n."PatientId" = t.patient_id AND n."RawTranscript" LIKE 'Seed de análise (exemplo) 9. %';

    IF n9."Id" IS NOT NULL THEN
      INSERT INTO "FollowUpItems" ("PatientId","ProviderId","NoteId","Description","CreatedAt")
      VALUES (t.patient_id, t.provider_id, n9."Id", 'Retomar a conversa com a mãe (exemplo)', n9."SignedAt");
    END IF;
    IF n6."Id" IS NOT NULL AND n8."Id" IS NOT NULL THEN
      INSERT INTO "FollowUpItems" ("PatientId","ProviderId","NoteId","Description","CreatedAt","ResolvedAt","ResolvedNoteId","ResolvedById")
      VALUES (t.patient_id, t.provider_id, n6."Id", 'Retomar o conflito com o colega (exemplo)', n6."SignedAt",
              n8."SignedAt", n8."Id", t.provider_id);
    END IF;
  END LOOP;
END $$;

-- F-15: four recorded patient quotes per seeded patient, each a phrase that is literally in the "data" section of the
-- note, with an exact ExcerptRef and the matching theme. Skipped for a patient that already has a quote on these notes.
--   note 2 familia, note 4 sobrecarga_jornada, note 6 conflito_no_trabalho, note 11 luto.
DO $$
DECLARE
  t record;
  q record;
  nt record;
  sec text;
  ref_id uuid;
  pos int;
BEGIN
  FOR t IN
    SELECT DISTINCT n."PatientId" AS patient_id, n."ProviderId" AS provider_id
    FROM "Notes" n
    WHERE n."RawTranscript" LIKE 'Seed de análise (exemplo)%'
      AND NOT EXISTS (
        SELECT 1 FROM "PatientQuotes" pq JOIN "Notes" n2 ON n2."Id" = pq."NoteId"
        WHERE n2."PatientId" = n."PatientId" AND n2."RawTranscript" LIKE 'Seed de análise (exemplo)%')
  LOOP
    FOR q IN
      SELECT * FROM (VALUES
        (2, 'conversa difícil com a mãe', 'familia'),
        (4, 'jornada de trabalho longa', 'sobrecarga_jornada'),
        (6, 'discussão com o colega de equipe', 'conflito_no_trabalho'),
        (11, 'falecimento da tia', 'luto')) AS v(note_no, phrase, code)
    LOOP
      SELECT n."Id", n."SignedAt" INTO nt FROM "Notes" n
        WHERE n."PatientId" = t.patient_id AND n."RawTranscript" LIKE 'Seed de análise (exemplo) ' || q.note_no || '. %';
      CONTINUE WHEN nt."Id" IS NULL;
      SELECT s."Content" INTO sec FROM "NoteSections" s WHERE s."NoteId" = nt."Id" AND s."Key" = 'data';
      pos := strpos(sec, q.phrase) - 1;
      CONTINUE WHEN pos < 0;
      INSERT INTO "ExcerptRefs" ("SourceType","SourceId","OffsetStart","OffsetEnd","DatedAt","ProviderId","SectionKey","Quote","Kind")
      VALUES ('note', nt."Id", pos, pos + length(q.phrase), nt."SignedAt", t.provider_id, 'data', q.phrase, 'exact')
      RETURNING "Id" INTO ref_id;
      INSERT INTO "PatientQuotes" ("NoteId","TermId","Text","ExcerptRefId","RecordedAt","AddedById")
      SELECT nt."Id", tt."Id", q.phrase, ref_id, nt."SignedAt", t.provider_id
      FROM "ThemeTerms" tt JOIN "ThemeVocabularies" v ON v."Id" = tt."VocabularyId" AND v."Active"
      WHERE tt."Code" = q.code;
    END LOOP;
  END LOOP;
END $$;

SELECT p."FirstName" || ' ' || p."LastName" AS patient, count(*) AS seeded_notes
FROM "Notes" n JOIN "Patients" p ON p."Id" = n."PatientId"
WHERE n."RawTranscript" LIKE 'Seed de análise (exemplo)%'
GROUP BY 1 ORDER BY 1;

COMMIT;
