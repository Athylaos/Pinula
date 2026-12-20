COPY (
    SELECT
        i.id,
        i.names ->> 'cs' AS name_cs,
        i.names ->> 'en' AS name_en,
        i.is_approved,
        u.code AS default_unit,
        sc.code AS shopping_category,
        i.calories, i.proteins, i.fats, i.saturated_fats, i.carbohydrates, i.sugars, i.fiber, i.salt,
        i.is_vegan, i.is_vegetarian, i.is_gluten_free, i.is_lactose_free,
        (SELECT count(*) FROM recipe_ingredients r WHERE r.ingredient_id = i.id) AS recipe_uses,
        (SELECT count(*) FROM meal_plan_ingredients m WHERE m.ingredient_id = i.id) AS meal_plan_uses,
        (SELECT count(*) FROM inventory_items v WHERE v.ingredient_id = i.id) AS inventory_uses,
        (SELECT count(*) FROM shopping_list_items s WHERE s.ingredient_id = i.id) AS shopping_uses,
        (SELECT count(*) FROM ingredient_units iu WHERE iu.ingredient_id = i.id) AS unit_count
    FROM ingredients i
    JOIN units u ON u.id = i.default_unit_id
    LEFT JOIN shopping_categories sc ON sc.id = i.shopping_category_id
    WHERE NOT i.is_deleted AND i.type = 0 AND i.barcode IS NULL
    ORDER BY i.names ->> 'cs'
) TO STDOUT WITH (FORMAT csv, HEADER);
