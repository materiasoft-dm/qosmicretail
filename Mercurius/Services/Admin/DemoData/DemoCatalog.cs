using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Mercurius.Services.Admin.DemoData
{
    /// <summary>
    /// Sample data for a demo business: a Philippine community pharmacy's catalog (prices in pesos,
    /// tablets and capsules sold per piece), its suppliers, customers and staff. Only used by
    /// <see cref="DemoTenantSeeder"/>; nothing here is read by the live app.
    /// </summary>
    public static class DemoCatalog
    {
        public sealed record ProductRow(string Category, string Name, string? Generic, string? Strength, string? Form,
            decimal Cost, decimal Price, double DailyUnits);

        // Category | Name | Generic | Strength | Form | Cost | Price | units sold per day (both branches)
        private const string Products = """
RX|Amlodipine RiteMed 5mg Tablet|Amlodipine|5mg|Tablet|2.10|4.50|38
RX|Amlodipine RiteMed 10mg Tablet|Amlodipine|10mg|Tablet|3.20|6.75|22
RX|Norvasc 5mg Tablet|Amlodipine|5mg|Tablet|28.50|42.00|6
RX|Losartan RiteMed 50mg Tablet|Losartan Potassium|50mg|Tablet|3.40|7.00|40
RX|Losartan RiteMed 100mg Tablet|Losartan Potassium|100mg|Tablet|5.10|10.50|14
RX|Cozaar 50mg Tablet|Losartan Potassium|50mg|Tablet|36.00|52.00|4
RX|Losartan + HCTZ Generika 50/12.5mg Tablet|Losartan + Hydrochlorothiazide|50mg/12.5mg|Tablet|5.80|11.00|10
RX|Metoprolol RiteMed 50mg Tablet|Metoprolol Tartrate|50mg|Tablet|2.20|4.75|16
RX|Carvedilol Generika 25mg Tablet|Carvedilol|25mg|Tablet|4.50|9.25|8
RX|Atenolol RiteMed 50mg Tablet|Atenolol|50mg|Tablet|1.60|3.50|7
RX|Felodipine ER 5mg Tablet|Felodipine|5mg|Tablet|6.80|13.50|5
RX|Telmisartan 40mg Tablet|Telmisartan|40mg|Tablet|7.20|14.00|6
RX|Hydrochlorothiazide 25mg Tablet|Hydrochlorothiazide|25mg|Tablet|1.10|2.50|6
RX|Furosemide 40mg Tablet|Furosemide|40mg|Tablet|1.40|3.00|5
RX|Spironolactone 25mg Tablet|Spironolactone|25mg|Tablet|4.20|8.50|3
RX|Atorvastatin RiteMed 20mg Tablet|Atorvastatin|20mg|Tablet|5.50|11.00|24
RX|Atorvastatin RiteMed 40mg Tablet|Atorvastatin|40mg|Tablet|8.20|16.00|10
RX|Lipitor 20mg Tablet|Atorvastatin|20mg|Tablet|52.00|74.00|3
RX|Rosuvastatin Generika 10mg Tablet|Rosuvastatin|10mg|Tablet|7.80|15.50|12
RX|Simvastatin RiteMed 20mg Tablet|Simvastatin|20mg|Tablet|3.00|6.50|8
RX|Clopidogrel RiteMed 75mg Tablet|Clopidogrel|75mg|Tablet|6.50|13.00|10
RX|Aspirin 80mg Tablet (Aspilets)|Acetylsalicylic Acid|80mg|Tablet|1.60|3.25|20
RX|Metformin RiteMed 500mg Tablet|Metformin Hydrochloride|500mg|Tablet|1.40|3.25|55
RX|Metformin RiteMed 850mg Tablet|Metformin Hydrochloride|850mg|Tablet|2.10|4.50|18
RX|Glucophage XR 500mg Tablet|Metformin Hydrochloride|500mg|Tablet|14.50|21.00|5
RX|Gliclazide RiteMed 80mg Tablet|Gliclazide|80mg|Tablet|2.80|6.00|12
RX|Glimepiride 2mg Tablet|Glimepiride|2mg|Tablet|4.10|8.50|7
RX|Sitagliptin 100mg Tablet|Sitagliptin|100mg|Tablet|28.00|42.00|3
RX|Amoxicillin RiteMed 500mg Capsule|Amoxicillin|500mg|Capsule|3.20|7.00|45
RX|Amoxicillin 250mg/5mL Suspension 60mL|Amoxicillin|250mg/5mL|Suspension|48.00|85.00|5
RX|Amoxil 500mg Capsule|Amoxicillin|500mg|Capsule|14.00|21.00|4
RX|Co-Amoxiclav 625mg Tablet|Amoxicillin + Clavulanic Acid|500mg/125mg|Tablet|22.00|38.00|12
RX|Augmentin 625mg Tablet|Amoxicillin + Clavulanic Acid|500mg/125mg|Tablet|58.00|82.00|3
RX|Cefalexin RiteMed 500mg Capsule|Cefalexin|500mg|Capsule|4.80|10.00|18
RX|Cefuroxime 500mg Tablet|Cefuroxime Axetil|500mg|Tablet|18.00|34.00|6
RX|Cefixime 200mg Capsule|Cefixime|200mg|Capsule|22.00|40.00|4
RX|Azithromycin RiteMed 500mg Tablet|Azithromycin|500mg|Tablet|28.00|52.00|8
RX|Clarithromycin 500mg Tablet|Clarithromycin|500mg|Tablet|24.00|45.00|4
RX|Ciprofloxacin RiteMed 500mg Tablet|Ciprofloxacin|500mg|Tablet|4.50|9.50|10
RX|Levofloxacin 500mg Tablet|Levofloxacin|500mg|Tablet|14.00|28.00|4
RX|Doxycycline 100mg Capsule|Doxycycline|100mg|Capsule|3.50|7.50|6
RX|Metronidazole RiteMed 500mg Tablet|Metronidazole|500mg|Tablet|2.20|5.00|8
RX|Cotrimoxazole 800/160mg Tablet|Sulfamethoxazole + Trimethoprim|800mg/160mg|Tablet|2.80|6.00|5
RX|Clindamycin 300mg Capsule|Clindamycin|300mg|Capsule|9.50|19.00|5
RX|Nitrofurantoin 100mg Capsule|Nitrofurantoin|100mg|Capsule|8.20|16.00|3
RX|Omeprazole RiteMed 20mg Capsule|Omeprazole|20mg|Capsule|3.80|8.00|30
RX|Omeprazole RiteMed 40mg Capsule|Omeprazole|40mg|Capsule|6.20|12.50|10
RX|Esomeprazole 40mg Tablet|Esomeprazole|40mg|Tablet|12.00|24.00|8
RX|Pantoprazole 40mg Tablet|Pantoprazole|40mg|Tablet|10.50|21.00|7
RX|Famotidine 20mg Tablet|Famotidine|20mg|Tablet|2.80|6.00|5
RX|Domperidone 10mg Tablet|Domperidone|10mg|Tablet|3.10|6.50|8
RX|Metoclopramide 10mg Tablet|Metoclopramide|10mg|Tablet|1.80|4.00|4
RX|Salbutamol 2mg Tablet|Salbutamol|2mg|Tablet|0.90|2.25|12
RX|Salbutamol Nebule 2.5mg/2.5mL|Salbutamol|2.5mg/2.5mL|Inhaler|9.50|18.00|22
RX|Ipratropium + Salbutamol Nebule (Combivent)|Ipratropium + Salbutamol|0.5mg/2.5mg|Inhaler|28.00|42.00|9
RX|Budesonide Nebule 500mcg/2mL|Budesonide|500mcg/2mL|Inhaler|38.00|62.00|4
RX|Ventolin Inhaler 100mcg 200 doses|Salbutamol|100mcg/dose|Inhaler|285.00|395.00|1.5
RX|Seretide Accuhaler 50/250mcg|Salmeterol + Fluticasone|50mcg/250mcg|Inhaler|1180.00|1495.00|0.4
RX|Montelukast 10mg Tablet|Montelukast|10mg|Tablet|9.80|19.50|9
RX|Prednisone 10mg Tablet|Prednisone|10mg|Tablet|1.70|3.75|6
RX|Prednisolone 15mg/5mL Syrup 60mL|Prednisolone|15mg/5mL|Syrup|78.00|125.00|1.5
RX|Dexamethasone 4mg Tablet|Dexamethasone|4mg|Tablet|1.90|4.00|4
RX|Methylprednisolone 16mg Tablet|Methylprednisolone|16mg|Tablet|14.00|26.00|3
RX|Celecoxib 200mg Capsule|Celecoxib|200mg|Capsule|6.50|13.50|9
RX|Etoricoxib 120mg Tablet|Etoricoxib|120mg|Tablet|22.00|38.00|5
RX|Meloxicam 15mg Tablet|Meloxicam|15mg|Tablet|3.20|7.00|5
RX|Naproxen Sodium 550mg Tablet|Naproxen Sodium|550mg|Tablet|4.10|8.50|6
RX|Tramadol 50mg Capsule|Tramadol|50mg|Capsule|6.80|14.00|3
RX|Allopurinol 100mg Tablet|Allopurinol|100mg|Tablet|1.40|3.25|8
RX|Colchicine 500mcg Tablet|Colchicine|500mcg|Tablet|4.80|9.50|3
RX|Febuxostat 40mg Tablet|Febuxostat|40mg|Tablet|18.00|32.00|2
RX|Levothyroxine 50mcg Tablet|Levothyroxine|50mcg|Tablet|4.20|8.50|7
RX|Methimazole 5mg Tablet|Methimazole|5mg|Tablet|5.10|10.00|3
RX|Sertraline 50mg Tablet|Sertraline|50mg|Tablet|9.50|19.00|3
RX|Escitalopram 10mg Tablet|Escitalopram|10mg|Tablet|11.00|22.00|2
RX|Gabapentin 300mg Capsule|Gabapentin|300mg|Capsule|8.50|17.00|4
RX|Pregabalin 75mg Capsule|Pregabalin|75mg|Capsule|12.00|24.00|3
RX|Betahistine 16mg Tablet|Betahistine|16mg|Tablet|6.80|13.50|6
RX|Cinnarizine 25mg Tablet|Cinnarizine|25mg|Tablet|3.10|6.50|4
RX|Tamsulosin 400mcg Capsule|Tamsulosin|400mcg|Capsule|14.00|27.00|3
RX|Finasteride 5mg Tablet|Finasteride|5mg|Tablet|16.00|30.00|2
RX|Sildenafil 50mg Tablet|Sildenafil|50mg|Tablet|38.00|75.00|3
RX|Isosorbide Mononitrate 30mg Tablet|Isosorbide Mononitrate|30mg|Tablet|7.50|14.50|4
RX|Trimetazidine MR 35mg Tablet|Trimetazidine|35mg|Tablet|9.20|18.00|5
RX|Ferrous Sulfate + Folic Acid Tablet|Ferrous Sulfate + Folic Acid|325mg/1mg|Tablet|1.20|2.75|14
RX|Mupirocin 2% Ointment 15g|Mupirocin|2%|Ointment|135.00|210.00|2
RX|Betamethasone Valerate Cream 15g|Betamethasone Valerate|0.1%|Cream|78.00|128.00|2
RX|Tobramycin Eye Drops 5mL|Tobramycin|0.3%|Drops|98.00|165.00|1.5
RX|Insulin Glargine Pen 100IU/mL|Insulin Glargine|100IU/mL|Injection|1150.00|1520.00|0.4
RX|Hyoscine Butylbromide 10mg Tablet (Buscopan)|Hyoscine N-Butylbromide|10mg|Tablet|9.80|17.50|8
RX|Mefenamic Acid RiteMed 500mg Capsule|Mefenamic Acid|500mg|Capsule|1.90|4.25|40
RX|Ponstan 500mg Capsule|Mefenamic Acid|500mg|Capsule|11.50|17.00|5
RX|Cetirizine RiteMed 10mg Tablet|Cetirizine|10mg|Tablet|1.80|4.50|35
RX|Fluconazole 150mg Capsule|Fluconazole|150mg|Capsule|28.00|55.00|3
RX|Ketoconazole 200mg Tablet|Ketoconazole|200mg|Tablet|7.50|15.00|2
RX|Acyclovir 400mg Tablet|Acyclovir|400mg|Tablet|6.20|12.50|3
RX|Lagundi 600mg Tablet (Ascof)|Vitex negundo|600mg|Tablet|4.80|8.50|20
OTC|Biogesic Paracetamol 500mg Tablet|Paracetamol|500mg|Tablet|3.60|5.50|120
OTC|Biogesic for Kids 250mg/5mL Syrup 60mL|Paracetamol|250mg/5mL|Syrup|68.00|95.00|5
OTC|Tempra Paracetamol 120mg/5mL Syrup 60mL|Paracetamol|120mg/5mL|Syrup|72.00|102.00|4
OTC|Calpol 250mg/5mL Suspension 60mL|Paracetamol|250mg/5mL|Suspension|82.00|115.00|2
OTC|Paracetamol RiteMed 500mg Tablet|Paracetamol|500mg|Tablet|0.90|2.00|70
OTC|Neozep Forte Tablet|Phenylephrine + Chlorphenamine + Paracetamol|10mg/2mg/500mg|Tablet|4.30|6.50|60
OTC|Bioflu Tablet|Phenylephrine + Chlorphenamine + Paracetamol|10mg/2mg/500mg|Tablet|5.40|8.00|55
OTC|Decolgen Forte Tablet|Phenylpropanolamine + Chlorphenamine + Paracetamol|25mg/2mg/500mg|Tablet|4.10|6.25|30
OTC|Tuseran Forte Capsule|Dextromethorphan + Phenylpropanolamine + Paracetamol|15mg/25mg/325mg|Capsule|6.30|9.50|25
OTC|Solmux 500mg Capsule|Carbocisteine|500mg|Capsule|7.80|11.50|40
OTC|Solmux Kids 200mg/5mL Suspension 60mL|Carbocisteine|200mg/5mL|Suspension|118.00|165.00|3
OTC|Robitussin DM Syrup 60mL|Dextromethorphan + Guaifenesin|15mg/100mg per 5mL|Syrup|125.00|175.00|2
OTC|Ascof Lagundi Forte Syrup 60mL|Vitex negundo|600mg/5mL|Syrup|92.00|135.00|3
OTC|Ambroxol RiteMed 30mg Tablet|Ambroxol|30mg|Tablet|1.30|3.00|18
OTC|Ambroxol 15mg/5mL Syrup 60mL|Ambroxol|15mg/5mL|Syrup|38.00|68.00|4
OTC|Loratadine RiteMed 10mg Tablet|Loratadine|10mg|Tablet|1.60|4.00|20
OTC|Claritin 10mg Tablet|Loratadine|10mg|Tablet|24.00|34.00|4
OTC|Allerkid Cetirizine 5mg/5mL Syrup 30mL|Cetirizine|5mg/5mL|Syrup|108.00|152.00|2
OTC|Virlix Cetirizine 10mg Tablet|Cetirizine|10mg|Tablet|18.00|26.50|6
OTC|Diphenhydramine 50mg Capsule|Diphenhydramine|50mg|Capsule|2.40|5.00|5
OTC|Alaxan FR Capsule|Ibuprofen + Paracetamol|200mg/325mg|Capsule|6.40|9.50|50
OTC|Medicol Advance 400mg Capsule|Ibuprofen|400mg|Capsule|5.60|8.25|28
OTC|Advil Ibuprofen 200mg Softgel|Ibuprofen|200mg|Capsule|6.80|10.00|10
OTC|Dolfenal 500mg Tablet|Mefenamic Acid|500mg|Tablet|14.50|21.50|6
OTC|Flanax Naproxen 275mg Tablet|Naproxen Sodium|275mg|Tablet|8.20|12.00|10
OTC|Kremil-S Tablet|Aluminum Hydroxide + Magnesium Hydroxide + Simeticone|178mg/233mg/30mg|Tablet|6.00|9.00|30
OTC|Gaviscon Double Action Sachet 10mL|Sodium Alginate + Antacid|10mL|Syrup|22.00|33.00|10
OTC|Maalox Plus Tablet|Aluminum Hydroxide + Magnesium Hydroxide + Simeticone|200mg/200mg/25mg|Tablet|7.20|11.00|6
OTC|Diatabs Loperamide 2mg Capsule|Loperamide|2mg|Capsule|5.40|8.00|25
OTC|Imodium 2mg Capsule|Loperamide|2mg|Capsule|11.00|16.00|4
OTC|Erceflora Bacillus clausii 2B Vial 5mL|Bacillus clausii|2 billion spores|Suspension|32.00|45.00|10
OTC|Hydrite ORS Sachet|Oral Rehydration Salts|4.1g|Powder|6.50|10.00|12
OTC|Dulcolax Bisacodyl 5mg Tablet|Bisacodyl|5mg|Tablet|7.20|11.00|8
OTC|Senokot Tablet|Senna|7.5mg|Tablet|6.00|9.50|4
OTC|Buscopan Venus Tablet|Hyoscine + Paracetamol|10mg/500mg|Tablet|14.00|20.00|8
OTC|Ceterizine + Phenylephrine (Disudrin) Syrup 60mL|Phenylephrine|5mg/5mL|Syrup|98.00|138.00|2
OTC|Strepsils Honey & Lemon Lozenge|Amylmetacresol + Dichlorobenzyl Alcohol|0.6mg/1.2mg|Lozenge|5.20|8.00|22
OTC|Difflam Lozenge|Benzydamine|3mg|Lozenge|7.50|11.50|6
OTC|Bactidol Mouthwash 60mL|Hexetidine|0.1%|Syrup|72.00|105.00|3
OTC|Betadine Gargle 60mL|Povidone-Iodine|1%|Syrup|92.00|135.00|2
OTC|Meclizine 25mg Tablet (Bonamine)|Meclizine|25mg|Tablet|9.80|14.50|6
OTC|Canesten Clotrimazole Cream 10g|Clotrimazole|1%|Cream|125.00|178.00|2
OTC|Daktarin Miconazole Cream 15g|Miconazole|2%|Cream|158.00|225.00|1.5
OTC|Hydrocortisone 1% Cream 10g|Hydrocortisone|1%|Cream|58.00|92.00|2
OTC|Eye Mo Moisturizing Eye Drops 7.5mL|Tetrahydrozoline|0.05%|Drops|108.00|149.00|3
OTC|Visine Original Eye Drops 15mL|Tetrahydrozoline|0.05%|Drops|158.00|219.00|1.5
OTC|Sinecod Forte 50mg Tablet|Butamirate Citrate|50mg|Tablet|18.00|26.00|4
OTC|Nasatapp Tablet|Brompheniramine + Phenylephrine|12mg/15mg|Tablet|6.50|9.50|8
OTC|Ibuprofen 100mg/5mL Suspension 60mL|Ibuprofen|100mg/5mL|Suspension|52.00|85.00|3
OTC|Cetirizine 5mg/5mL Syrup 60mL (RiteMed)|Cetirizine|5mg/5mL|Syrup|42.00|72.00|3
OTC|Lagundi Syrup 120mL (RiteMed)|Vitex negundo|300mg/5mL|Syrup|62.00|98.00|3
OTC|Salonpas Patch 10s|Methyl Salicylate + Menthol|10 patches|Patch|72.00|98.00|6
VIT|Enervon Multivitamins Tablet|Multivitamins + Minerals||Tablet|5.40|8.00|30
VIT|Enervon Activ Tablet|Multivitamins + Minerals||Tablet|7.20|10.50|8
VIT|Centrum Advance Tablet|Multivitamins + Minerals||Tablet|9.80|14.50|10
VIT|Centrum Silver Tablet|Multivitamins + Minerals||Tablet|12.00|17.50|5
VIT|Stresstabs Multivitamins + Iron Tablet|Multivitamins + Iron||Tablet|8.20|12.00|10
VIT|Conzace Multivitamins Capsule|Multivitamins + Minerals||Capsule|11.50|16.50|9
VIT|Myra E 400IU Capsule|Vitamin E|400IU|Softgel|5.80|8.50|15
VIT|Poten-Cee 500mg Tablet|Ascorbic Acid|500mg|Tablet|3.70|5.50|35
VIT|Poten-Cee Forte 1000mg Tablet|Ascorbic Acid|1000mg|Tablet|6.40|9.50|8
VIT|Fern-C Sodium Ascorbate 568mg Capsule|Sodium Ascorbate|568mg|Capsule|5.40|8.00|25
VIT|Immunpro Sodium Ascorbate + Zinc Tablet|Sodium Ascorbate + Zinc|500mg/10mg|Tablet|7.20|10.50|20
VIT|Ascorbic Acid RiteMed 500mg Tablet|Ascorbic Acid|500mg|Tablet|1.10|2.50|30
VIT|Ceelin Plus Syrup 120mL|Ascorbic Acid + Zinc|100mg/5mL|Syrup|142.00|198.00|5
VIT|Ceelin Chewables 100s|Ascorbic Acid|100mg|Chewable|295.00|410.00|1
VIT|Cherifer Syrup with Zinc 120mL|Multivitamins + Zinc + Taurine||Syrup|148.00|208.00|4
VIT|Cherifer Forte Capsule|Multivitamins + Zinc + Taurine||Capsule|12.00|17.00|6
VIT|Growee Syrup 120mL|Multivitamins + Lysine||Syrup|132.00|185.00|3
VIT|Propan TLC Syrup 120mL|Multivitamins + Taurine + Lysine||Syrup|128.00|180.00|3
VIT|Nutroplex Syrup 120mL|Multivitamins + Iron + Lysine||Syrup|112.00|160.00|2
VIT|Tiki-Tiki Plus Drops 15mL|Multivitamins||Liquid|102.00|145.00|2
VIT|Appebon Kid Syrup 120mL|Multivitamins + Lysine||Syrup|152.00|215.00|2
VIT|Neurobion Tablet|Vitamin B1 + B6 + B12|100mg/200mg/200mcg|Tablet|17.50|24.50|12
VIT|Revicon Forte Capsule|Multivitamins + Ginseng||Capsule|7.20|10.50|5
VIT|Pharmaton Capsule|Ginseng + Multivitamins||Softgel|16.50|23.50|4
VIT|Caltrate Plus Tablet|Calcium + Vitamin D3 + Minerals|600mg/400IU|Tablet|10.80|15.50|8
VIT|Calcium Carbonate + Vitamin D 500mg Tablet|Calcium Carbonate + Vitamin D3|500mg/200IU|Tablet|2.20|4.50|10
VIT|Obimin Plus Prenatal Tablet|Prenatal Multivitamins||Tablet|9.80|14.00|6
VIT|Hemarate FA Capsule|Ferrous Sulfate + Folic Acid||Capsule|5.20|7.75|6
VIT|Folic Acid 5mg Tablet|Folic Acid|5mg|Tablet|0.90|2.00|8
VIT|Zinc Sulfate (Zinc Plus) 20mg/5mL Syrup 60mL|Zinc|20mg/5mL|Syrup|62.00|95.00|2
VIT|Glucosamine Sulfate 500mg Capsule|Glucosamine|500mg|Capsule|6.80|12.00|6
VIT|Fish Oil Omega-3 1000mg Softgel|Omega-3 Fatty Acids|1000mg|Softgel|4.50|8.00|10
VIT|Vitamin B Complex Tablet (RiteMed)|Vitamin B Complex||Tablet|1.30|3.00|10
VIT|Biotin 5000mcg Capsule|Biotin|5000mcg|Capsule|6.20|11.00|3
VIT|Lactum Powdered Milk 3+ 1.2kg|Milk Supplement||Powder|585.00|705.00|1.2
VIT|Ensure Gold Vanilla 400g|Adult Nutrition||Powder|725.00|875.00|0.8
VIT|Glucerna Triple Care Vanilla 400g|Diabetic Nutrition||Powder|765.00|925.00|0.6
VIT|Anmum Materna Chocolate 400g|Maternal Milk||Powder|365.00|445.00|0.6
VIT|Moringa (Malunggay) 500mg Capsule|Moringa oleifera|500mg|Capsule|2.10|4.50|5
PC|Safeguard Pure White Bar Soap 135g|||Piece|42.00|55.00|8
PC|Safeguard Liquid Hand Soap 225mL|||Piece|98.00|128.00|2
PC|Dove Beauty Bar 135g|||Piece|62.00|79.00|3
PC|Palmolive Naturals Shampoo 180mL|||Piece|105.00|135.00|2
PC|Head & Shoulders Shampoo 170mL|||Piece|152.00|189.00|2
PC|Sunsilk Shampoo Sachet 12mL|||Piece|5.20|7.00|10
PC|Colgate Great Regular Flavor Toothpaste 150g|||Piece|92.00|118.00|5
PC|Close-Up Red Hot Toothpaste 145g|||Piece|88.00|112.00|3
PC|Sensodyne Repair & Protect 100g|||Piece|238.00|295.00|1.5
PC|Oral-B Toothbrush Medium|||Piece|42.00|58.00|3
PC|Colgate Plax Mouthwash 250mL|||Piece|128.00|162.00|1.5
PC|Listerine Cool Mint 250mL|||Piece|165.00|208.00|1.5
PC|Rexona Women Roll-On 50mL|||Piece|102.00|128.00|1.5
PC|Rexona Men Roll-On 50mL|||Piece|102.00|128.00|1.5
PC|Nivea Body Lotion 125mL|||Piece|152.00|190.00|1
PC|Vaseline Healthy White Lotion 200mL|||Piece|168.00|209.00|1
PC|Johnson's Baby Powder 100g|||Piece|62.00|79.00|3
PC|Efficascent Oil Regular 100mL|||Piece|78.00|98.00|5
PC|Efficascent Oil Extreme 50mL|||Piece|62.00|79.00|3
PC|White Flower Embrocation 20mL|||Piece|98.00|128.00|2
PC|Vicks VapoRub 25g|||Piece|92.00|118.00|4
PC|Vicks Inhaler|||Piece|62.00|79.00|3
PC|Katinko Ointment 10g|||Piece|32.00|42.00|4
PC|Tiger Balm White 10g|||Piece|78.00|99.00|2
PC|Off! Lotion Insect Repellent 50mL|||Piece|78.00|98.00|2
PC|Human Nature Sunflower Beauty Oil 50mL|||Piece|142.00|179.00|0.8
PC|Whisper Wings Sanitary Napkin 8s|||Pack|38.00|49.00|4
PC|Modess Cottony Soft Napkin 8s|||Pack|32.00|42.00|3
PC|Gillette Blue II Razor|||Piece|28.00|38.00|3
PC|Cotton Buds 100s|||Pack|28.00|39.00|3
PC|Belo Essentials Sunscreen SPF50 50mL|||Piece|248.00|299.00|0.6
PC|Cetaphil Gentle Skin Cleanser 125mL|||Piece|418.00|509.00|0.6
PC|Physiogel Daily Moisture Lotion 100mL|||Piece|548.00|665.00|0.3
PC|Lactacyd Feminine Wash 150mL|||Piece|158.00|198.00|1
PC|Betadine Feminine Wash 100mL|||Piece|172.00|215.00|0.6
PC|Hapee Toothpaste 100mL|||Piece|42.00|55.00|3
PC|Silka Papaya Soap 135g|||Piece|38.00|49.00|3
BABY|EQ Dry Diapers Medium 40s|||Pack|365.00|445.00|2
BABY|EQ Dry Diapers Large 36s|||Pack|365.00|445.00|2
BABY|Pampers Baby Dry Medium 30s|||Pack|418.00|509.00|1
BABY|Huggies Dry Pants Large 30s|||Pack|442.00|539.00|1
BABY|MamyPoko Pants Extra Dry XL 26s|||Pack|468.00|569.00|0.8
BABY|Pampers Baby Wipes 80s|||Pack|142.00|179.00|2
BABY|Unilove Baby Wipes 30s|||Pack|42.00|55.00|3
BABY|Johnson's Baby Bath 200mL|||Piece|128.00|162.00|1.5
BABY|Johnson's Baby Oil 125mL|||Piece|142.00|179.00|1
BABY|Tiny Buds Rice Baby Powder 100g|||Piece|142.00|179.00|1
BABY|Calmoseptine Ointment 3.5g|||Piece|28.00|38.00|4
BABY|Drapolene Cream 55g|||Piece|238.00|295.00|0.5
BABY|Lactum 0-6 Months Infant Formula 350g|||Box|268.00|325.00|1
BABY|Bonna 0-6 Months 900g|||Box|548.00|659.00|0.6
BABY|S-26 Gold One 400g|||Box|768.00|929.00|0.3
BABY|Nestogen One 800g|||Box|498.00|599.00|0.6
BABY|Cerelac Rice & Milk 120g|||Box|72.00|92.00|1.5
BABY|Feeding Bottle 8oz (Farlin)|||Piece|158.00|199.00|0.6
BABY|Silicone Nipple 2s (Pigeon)|||Pack|128.00|162.00|0.5
BABY|Baby Thermometer Digital Flexible|||Piece|128.00|179.00|0.4
BABY|Nasal Aspirator Baby|||Piece|88.00|125.00|0.3
MED|Surgical Face Mask 3-ply 50s|||Box|95.00|145.00|3
MED|KN95 Face Mask 10s|||Pack|85.00|130.00|1.5
MED|Examination Gloves Latex Medium 100s|||Box|265.00|345.00|0.8
MED|Disposable Syringe 3mL 100s|||Box|328.00|420.00|0.3
MED|Disposable Syringe 1mL (Insulin) 10s|||Pack|68.00|98.00|0.8
MED|Absorbent Cotton Balls 150s|||Pack|38.00|55.00|2
MED|Absorbent Cotton Roll 100g|||Roll|58.00|82.00|1
MED|Gauze Pads 4x4 Sterile 10s|||Pack|42.00|65.00|2
MED|Micropore Surgical Tape 1in|||Roll|52.00|75.00|1.5
MED|Elastic Bandage 3in|||Roll|42.00|65.00|1
MED|Green Cross Isopropyl Alcohol 70% 500mL|||Piece|78.00|98.00|8
MED|Green Cross Ethyl Alcohol 70% 250mL|||Piece|48.00|62.00|5
MED|Casino Ethyl Alcohol 70% 500mL|||Piece|76.00|95.00|4
MED|Alcohol Swabs 100s|||Box|62.00|92.00|1
MED|Adult Diapers Medium 10s (Certainty)|||Pack|345.00|425.00|0.8
MED|Underpads 60x90 10s|||Pack|188.00|245.00|0.4
MED|Urine Bag 2000mL|||Piece|42.00|68.00|0.3
MED|Nebulizer Kit Adult|||Piece|68.00|110.00|0.5
MED|Nebulizer Kit Pediatric|||Piece|68.00|110.00|0.5
MED|Glucose Test Strips 50s (Accu-Chek Instant)|||Box|895.00|1150.00|0.4
MED|Lancets 100s|||Box|188.00|260.00|0.3
MED|Hot & Cold Compress Bag|||Piece|98.00|145.00|0.3
MED|Arm Sling Adult|||Piece|98.00|150.00|0.2
FA|Band-Aid Plastic Strips 10s|||Pack|28.00|39.00|5
FA|Band-Aid Plastic Strips 100s|||Box|182.00|235.00|0.5
FA|Betadine Antiseptic Solution 60mL|||Piece|158.00|198.00|2
FA|Betadine Antiseptic Solution 15mL|||Piece|58.00|75.00|3
FA|Hydrogen Peroxide 3% 120mL|||Piece|32.00|45.00|2
FA|Agua Oxinada 60mL|||Piece|22.00|32.00|2
FA|Mercurochrome Solution 15mL|||Piece|22.00|32.00|1
FA|Burn Ointment (Silver Sulfadiazine) 25g|||Piece|188.00|245.00|0.5
FA|Bactroban Ointment 5g|||Piece|285.00|355.00|0.6
FA|First Aid Kit Basic|||Kit|295.00|420.00|0.2
FA|Trauma Bandage Triangular|||Piece|38.00|60.00|0.4
FA|Instant Cold Pack|||Piece|58.00|85.00|0.4
FA|Calamine Lotion 60mL|||Piece|48.00|68.00|1
FA|Sterile Water for Irrigation 500mL|||Piece|58.00|85.00|0.5
FA|Plaster Strip Waterproof 10s|||Pack|42.00|58.00|1.5
DEV|Digital Thermometer (Omron MC-246)|||Piece|182.00|250.00|1
DEV|Infrared Forehead Thermometer|||Piece|785.00|1150.00|0.15
DEV|Blood Pressure Monitor Upper Arm (Omron HEM-7120)|||Piece|1985.00|2650.00|0.15
DEV|Blood Pressure Monitor Wrist|||Piece|1385.00|1890.00|0.1
DEV|Glucometer Kit (Accu-Chek Instant)|||Kit|985.00|1350.00|0.12
DEV|Compressor Nebulizer (Omron NE-C101)|||Piece|2150.00|2890.00|0.12
DEV|Pulse Oximeter Fingertip|||Piece|485.00|750.00|0.2
DEV|Pill Organizer Weekly|||Piece|42.00|75.00|0.5
DEV|Walking Cane Adjustable|||Piece|385.00|550.00|0.08
DEV|Hot Water Bag 2L|||Piece|158.00|225.00|0.2
FP|Trust Pill (Levonorgestrel + Ethinylestradiol) 28s|||Pack|42.00|58.00|3
FP|Lady Pills 28s|||Pack|48.00|65.00|1.5
FP|Daphne Pill 28s|||Pack|68.00|92.00|1.5
FP|Althea 21s|||Pack|468.00|585.00|0.4
FP|Diane-35 21s|||Pack|628.00|765.00|0.3
FP|Depo-Trust Injectable 150mg/mL|||Piece|158.00|220.00|0.3
FP|Trust Condom Classic 3s|||Pack|32.00|45.00|3
FP|Durex Fetherlite 3s|||Pack|92.00|125.00|1
FP|Pregnancy Test Kit (Cassette)|||Kit|28.00|50.00|2
FP|Pregnancy Test Midstream (Clearblue)|||Kit|298.00|395.00|0.3
FP|Ovulation Test Strips 10s|||Pack|188.00|265.00|0.2
""";

        public static readonly IReadOnlyDictionary<string, string> CategoryNames = new Dictionary<string, string>
        {
            ["RX"] = "Prescription Drugs",
            ["OTC"] = "OTC Medicines",
            ["VIT"] = "Vitamins & Supplements",
            ["PC"] = "Personal Care",
            ["BABY"] = "Baby Care",
            ["MED"] = "Medical Supplies",
            ["FA"] = "First Aid",
            ["DEV"] = "Health Devices",
            ["FP"] = "Family Planning",
        };

        public static IReadOnlyList<ProductRow> LoadProducts()
        {
            var rows = new List<ProductRow>();
            foreach (var raw in Products.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var p = line.Split('|');
                if (p.Length != 8) throw new InvalidOperationException("Bad demo product line: " + line);
                rows.Add(new ProductRow(p[0], p[1], Blank(p[2]), Blank(p[3]), Blank(p[4]),
                    decimal.Parse(p[5], CultureInfo.InvariantCulture), decimal.Parse(p[6], CultureInfo.InvariantCulture),
                    double.Parse(p[7], CultureInfo.InvariantCulture)));
            }
            return rows;
        }

        private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

        /// <summary>Distributors. The first ones carry medicines, the rest general merchandise.</summary>
        public static readonly string[] Suppliers =
        {
            "Zuellig Pharma Corporation",
            "Metro Drug Inc.",
            "DKSH Philippines",
            "United Laboratories (RiteMed) Trade",
            "Pharmawealth Distribution",
            "Medethix Inc.",
            "Ambica International Trading",
            "Mercury Medical Supplies Trading",
            "Prime Health Products Distributor",
            "Unilever & P&G Wholesale (Divisoria)",
            "Baby Essentials Trading",
            "Omron Healthcare Distributor PH",
        };

        public static readonly string[] FirstNames =
        {
            "Maria", "Jose", "Juan", "Ana", "Mark", "John Paul", "Kristine", "Angelica", "Michael", "Jennifer",
            "Rodel", "Mylene", "Ramon", "Liza", "Carlo", "Patricia", "Joshua", "Princess", "Nestor", "Rowena",
            "Arnel", "Cristina", "Paolo", "Jasmine", "Rogelio", "Marites", "Danilo", "Grace", "Edgardo", "Lorna",
            "Jericho", "Bea", "Kevin", "Camille", "Rafael", "Hazel", "Alvin", "Shiela", "Benjie", "Teresita",
            "Romeo", "Erlinda", "Francis", "Joy", "Gerald", "Kimberly", "Wilfredo", "Analyn", "Ronald", "Divina",
        };

        public static readonly string[] LastNames =
        {
            "Santos", "Reyes", "Cruz", "Bautista", "Ocampo", "Garcia", "Mendoza", "Torres", "Tomas", "Andrada",
            "Castillo", "Flores", "Villanueva", "Ramos", "Castro", "Rivera", "Aquino", "Navarro", "Salazar", "Mercado",
            "De Leon", "Dela Cruz", "Gonzales", "Lopez", "Francisco", "Pascual", "Soriano", "Manalo", "Domingo", "Valdez",
            "Aguilar", "Fernandez", "Del Rosario", "Lim", "Tan", "Sy", "Gatchalian", "Pangilinan", "Dizon", "Lacson",
        };

        public static readonly string[] Barangays =
        {
            "Loyola Heights, Quezon City", "Teachers Village, Quezon City", "Project 4, Quezon City", "Cubao, Quezon City",
            "Concepcion Uno, Marikina", "Sto. Niño, Marikina", "Parang, Marikina", "Marikina Heights, Marikina",
            "San Roque, Marikina", "Krus na Ligas, Quezon City", "UP Campus, Quezon City", "Cainta, Rizal",
        };

        /// <summary>Clinics and health centers that buy wholesale.</summary>
        public static readonly string[] BusinessCustomers =
        {
            "St. Jude Family Clinic",
            "Barangay San Roque Health Center",
            "Dr. Reyes Pediatric Clinic",
            "Marikina Valley Diagnostic Center",
            "Loyola Heights Dental Care",
        };

        public static readonly string[] Allergies = { "Penicillin", "Sulfa drugs", "Aspirin", "NSAIDs", "Seafood", "None known" };
        public static readonly string[] Conditions = { "Hypertension", "Type 2 diabetes", "Asthma", "High cholesterol", "Gout", "Hypothyroidism" };

        public sealed record StaffMember(string FirstName, string LastName, string EmailLocalPart, string Role, int Branch);

        /// <summary>Branch 0 = main branch, 1 = second branch.</summary>
        public static readonly StaffMember[] Staff =
        {
            new("Maria Teresa", "Villanueva", "tess.villanueva", "Administrator", 0),
            new("Ramon", "Dizon", "ramon.dizon", "Pharmacist", 0),
            new("Kristine", "Soriano", "kristine.soriano", "Pharmacist", 1),
            new("Jericho", "Manalo", "jericho.manalo", "Cashier", 0),
            new("Angelica", "Pascual", "angelica.pascual", "Cashier", 0),
            new("Paolo", "Aguilar", "paolo.aguilar", "Cashier", 1),
            new("Liza", "Navarro", "liza.navarro", "Inventory Clerk", 0),
        };

        public static string Slug(string s) =>
            new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }
}
