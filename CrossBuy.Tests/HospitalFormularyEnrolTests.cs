using CrossBuy.BL.Hospital;
using Xunit;

namespace CrossBuy.Tests
{
	/// The saline gap: one rule says what a hospital medicine is, and the pharmacy adds an item to the list with a drug
	/// record, never by changing its kind (its price group).
	public class HospitalFormularyEnrolTests
	{
		[Theory]
		[InlineData("Medicine", null, false, true)]          // a medicine category
		[InlineData("Consumable", null, false, false)]       // a supply: not a medicine
		[InlineData("Consumable", null, true, true)]         // saline with the dialysis supplies, given a drug record
		[InlineData("Medicine", "Consumable", false, false)] // its own enrolment wins over its category's
		[InlineData(null, "Medicine", false, true)]
		[InlineData(null, null, false, false)]               // not in the catalogue at all
		[InlineData(null, null, true, true)]
		public void A_medicine_is_its_kind_or_its_drug_record(string? categoryKind, string? ownKind, bool hasDrugRecord, bool medicine) =>
			Assert.Equal(medicine, HospitalMedicines.IsMedicine(categoryKind, ownKind, hasDrugRecord));

		[Theory]
		[InlineData(true, false, false, true)]   // an edit of a medicine on the list
		[InlineData(false, false, true, false)]  // an item off the list is not described by an ordinary save
		[InlineData(false, true, true, true)]    // the pharmacist adds an active item of the company
		[InlineData(false, true, false, false)]  // another company's item, or an inactive one
		public void The_pharmacy_describes_a_listed_item_or_one_it_adds(bool onList, bool addToList, bool activeItemOfCompany, bool may) =>
			Assert.Equal(may, HospitalMedicines.MayDescribe(onList, addToList, activeItemOfCompany));
	}
}
