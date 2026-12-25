-- Run after the AddCategoryCode migration. Running it again changes nothing.
BEGIN;

DO $$
BEGIN
    IF (SELECT count(*) FROM categories WHERE id IN (
        '5fd21528-1a57-4995-9236-e44693993bf7',
        'ff1a8c89-6ebe-4937-9e56-06a37b6c6bff',
        '91be3027-352e-4f26-b95f-2cf0ad58a389',
        'd8b0006c-8b82-4220-a548-adde18b6327d',
        '92f494ea-2433-44b5-a84c-e69aa879fd85',
        '9d663415-fed4-48dd-91b2-8201d476506c',
        '9a8029dc-0edd-4a52-883d-2d7701b330f1',
        '183833f6-83ad-4f47-b72b-8bbaaa22d3a1',
        '9adff906-22a1-4f7c-b75c-733f0994dae3'
    )) <> 9 THEN
        RAISE EXCEPTION 'Some of the original categories are missing, check their ids first.';
    END IF;
END $$;

UPDATE categories AS c
SET code = v.code
FROM (VALUES
    ('d8b0006c-8b82-4220-a548-adde18b6327d'::uuid, 'DIETS'),
    ('92f494ea-2433-44b5-a84c-e69aa879fd85'::uuid, 'VEGETARIAN'),
    ('9d663415-fed4-48dd-91b2-8201d476506c'::uuid, 'VEGAN'),
    ('9a8029dc-0edd-4a52-883d-2d7701b330f1'::uuid, 'HIGH_PROTEIN'),
    ('183833f6-83ad-4f47-b72b-8bbaaa22d3a1'::uuid, 'GLUTEN_FREE'),
    ('9adff906-22a1-4f7c-b75c-733f0994dae3'::uuid, 'LOW_CARB')
) AS v (id, code)
WHERE c.id = v.id;

INSERT INTO categories (id, parent_category_id, code, sort_order, names, picture_url)
VALUES
    ('1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, NULL, 50, '{"cs": "Způsob přípravy", "en": "Cooking method"}', 'default_category.png'),
    ('b355132f-11ac-4c08-9a9e-8f0d209d16b5', NULL, NULL, 60, '{"cs": "Příležitosti", "en": "Occasions"}', 'default_category.png'),
    ('2a78a172-ac00-4578-9903-4cf9c9859a68', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 45, '{"cs": "Předkrmy a chuťovky", "en": "Appetizers"}', 'default_category.png'),
    ('ee3eb5a9-9f6e-4187-b01b-e3882e90b715', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 53, '{"cs": "Saláty", "en": "Salads"}', 'default_category.png'),
    ('ac4371ac-9ca3-44ae-864f-dd493e23719e', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 56, '{"cs": "Přílohy", "en": "Side dishes"}', 'default_category.png'),
    ('02f84dd5-a174-47e1-a979-4cee70596444', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 70, '{"cs": "Pečivo a chléb", "en": "Bread and pastries"}', 'default_category.png'),
    ('957dd374-f020-4e8f-81fe-e788266e8eae', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 80, '{"cs": "Omáčky, dipy a pomazánky", "en": "Sauces, dips and spreads"}', 'default_category.png'),
    ('81b2d809-fb30-4434-8b76-5df00e3a87df', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 90, '{"cs": "Nápoje", "en": "Drinks"}', 'default_category.png'),
    ('7fbb0039-0fb4-4dd8-88f9-50019f1d3c39', '5fd21528-1a57-4995-9236-e44693993bf7', NULL, 100, '{"cs": "Zavařeniny a nakládané", "en": "Preserves and pickles"}', 'default_category.png'),
    ('af478c68-b589-4ddf-be27-e31e98697a08', 'd8b0006c-8b82-4220-a548-adde18b6327d', 'LACTOSE_FREE', 45, '{"cs": "Bezlaktózové", "en": "Lactose-free"}', 'default_category.png'),
    ('4631d503-b5c9-49d1-9f1b-762043d00910', 'ff1a8c89-6ebe-4937-9e56-06a37b6c6bff', NULL, 5, '{"cs": "Česká", "en": "Czech"}', 'default_category.png'),
    ('7af5acf4-d0ec-4343-8eee-7f8231606dfe', 'ff1a8c89-6ebe-4937-9e56-06a37b6c6bff', NULL, 25, '{"cs": "Indická", "en": "Indian"}', 'default_category.png'),
    ('261b82f8-828e-4eae-a4eb-d806f85c2098', 'ff1a8c89-6ebe-4937-9e56-06a37b6c6bff', NULL, 45, '{"cs": "Francouzská", "en": "French"}', 'default_category.png'),
    ('fb9c91f8-cec3-48cd-9484-e80fd69dfc2c', 'ff1a8c89-6ebe-4937-9e56-06a37b6c6bff', NULL, 47, '{"cs": "Blízkovýchodní", "en": "Middle Eastern"}', 'default_category.png'),
    ('87c11daf-dc5d-4d2c-a444-2c22cb39ae94', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 25, '{"cs": "Mleté maso", "en": "Ground meat"}', 'default_category.png'),
    ('761cd9f8-942d-4904-adb6-d718e9dc0979', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 35, '{"cs": "Ryby", "en": "Fish"}', 'default_category.png'),
    ('c239c072-baf1-40ad-9dcf-230b5151d11d', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 50, '{"cs": "Rýže a obiloviny", "en": "Rice and grains"}', 'default_category.png'),
    ('dd0ff215-6de0-4ed1-9c98-2f2c57b3639e', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 60, '{"cs": "Brambory", "en": "Potatoes"}', 'default_category.png'),
    ('9ed3ced4-3427-4506-9ade-9846940345c8', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 70, '{"cs": "Luštěniny", "en": "Legumes"}', 'default_category.png'),
    ('b80a089e-1d2d-4fe2-b951-d43ee051bb34', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 75, '{"cs": "Tofu a alternativy masa", "en": "Tofu and meat alternatives"}', 'default_category.png'),
    ('212ce1f7-1923-46f5-87b5-04e0e53ebc8b', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 80, '{"cs": "Zelenina", "en": "Vegetables"}', 'default_category.png'),
    ('51213f05-99e5-4564-a2be-0c7dd9db64f5', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 90, '{"cs": "Houby", "en": "Mushrooms"}', 'default_category.png'),
    ('ba6e009a-7c2f-4a0c-8dc8-ca9fb6ad4075', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 100, '{"cs": "Ovoce", "en": "Fruit"}', 'default_category.png'),
    ('5c37aa24-cfac-4129-9cd0-446735198a28', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 110, '{"cs": "Vejce", "en": "Eggs"}', 'default_category.png'),
    ('9c2128e7-7308-42ef-9153-12e717798283', '91be3027-352e-4f26-b95f-2cf0ad58a389', NULL, 120, '{"cs": "Sýry a mléčné výrobky", "en": "Cheese and dairy"}', 'default_category.png'),
    ('b8d7a3ff-cde1-4953-8d24-f53e3e45b107', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 10, '{"cs": "Z jednoho hrnce", "en": "One-pot"}', 'default_category.png'),
    ('96379e60-5e78-46e6-a301-ae069022feec', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 20, '{"cs": "Z trouby", "en": "Oven-baked"}', 'default_category.png'),
    ('01030d30-c7c6-4acc-88d4-aaf9e1ef0c0c', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 30, '{"cs": "Airfryer", "en": "Air fryer"}', 'default_category.png'),
    ('5c8f104c-7a5d-4046-8637-e4e49a6fd5e6', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 40, '{"cs": "Pomalý hrnec", "en": "Slow cooker"}', 'default_category.png'),
    ('53bd6f5a-bb65-4c44-bc35-44e885e54676', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 50, '{"cs": "Grilování", "en": "Grilling"}', 'default_category.png'),
    ('2a94d792-63d3-4b6d-a0ce-94aba7cb08b5', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 60, '{"cs": "Bez vaření", "en": "No-cook"}', 'default_category.png'),
    ('4879b4df-28af-4f62-af7c-60d62a8b7420', '1e435dd8-3cef-476c-a2f2-c0d30d9f524d', NULL, 70, '{"cs": "Do krabičky", "en": "Lunch box"}', 'default_category.png'),
    ('0c2db43f-805d-4591-a104-51f7f6cd8ad9', 'b355132f-11ac-4c08-9a9e-8f0d209d16b5', NULL, 10, '{"cs": "Vánoce", "en": "Christmas"}', 'default_category.png'),
    ('0e2c6b25-00ab-42da-a932-dbe7ebecde1c', 'b355132f-11ac-4c08-9a9e-8f0d209d16b5', NULL, 20, '{"cs": "Velikonoce", "en": "Easter"}', 'default_category.png'),
    ('9a1b7005-a6c8-4098-8bdc-64bce32e3704', 'b355132f-11ac-4c08-9a9e-8f0d209d16b5', NULL, 30, '{"cs": "Oslavy a návštěvy", "en": "Parties and guests"}', 'default_category.png'),
    ('a7ba638a-8d3c-47e1-a45e-75f86d8b75db', 'b355132f-11ac-4c08-9a9e-8f0d209d16b5', NULL, 40, '{"cs": "Pro děti", "en": "For kids"}', 'default_category.png')
ON CONFLICT (id) DO NOTHING;

COMMIT;
