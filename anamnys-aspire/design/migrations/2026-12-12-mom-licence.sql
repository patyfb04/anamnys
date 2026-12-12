-- MOM-D and MOM-A become unavailable (user, 2026-12-12): Anamnys uses only instruments whose licence allows free
-- commercial use. Guilford Press and mindovermood.com forbid reproduction on a site or platform and any commercial
-- use of the A Mente Vencendo o Humor inventories (already recorded in SourceRef since 2026-10-18). Enabled false and
-- LicenseMode 'vedado_digital' put both in the unavailable regime (no opt-in path); applications already recorded
-- stay visible and removable. Idempotent. Chapter 21.
UPDATE "Instruments"
SET "Enabled" = false,
    "LicenseMode" = 'vedado_digital',
    "StatusExplanation" = 'Os inventários de A Mente Vencendo o Humor estão na lista de instrumentos não privativos do SATEPSI, mas a Guilford Press e o site oficial vedam o uso em plataformas e o uso comercial. Como o Anamnys é um serviço pago, ele não registra novos escores destes inventários. Os registros que você já fez continuam visíveis no prontuário e podem ser removidos. Você pode seguir aplicando o inventário pelo livro (Artmed, 2ª ed.) e anotar o resultado na nota da sessão.'
WHERE "Code" IN ('MOM-D', 'MOM-A')
  AND ("Enabled" OR "LicenseMode" <> 'vedado_digital');
